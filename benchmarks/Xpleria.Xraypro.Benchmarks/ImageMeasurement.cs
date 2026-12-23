using System.Diagnostics;
using System.Globalization;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Benchmarks;

/// <summary>
/// Time and memory of whole images, split into the steps that a caller waits for. The first image of the process also
/// holds the start-up of .NET; the following ones do not. All stamps come from outside, through the public interfaces.
/// </summary>
internal static class ImageMeasurement
{
    /// <summary>
    /// Arguments: side in metres, pixel in metres, threads, number of images, top of a mast in metres (0 for none), how far
    /// north of the middle it stands, and the direction of the picture's upper edge in degrees (left out: that of the radar).
    /// </summary>
    public static async Task RunAsync(string[] args)
    {
        double side = Number(0, 1000);
        double pixel = Number(1, 0.5);
        int threads = (int)Number(2, Math.Max(1, Environment.ProcessorCount - 1));
        int images = (int)Number(3, 6);

        // The view of the design's example: 3 km high, 10 km away, 16.7 degrees below the horizontal.
        var centre = new GeoPoint(50, 9);
        GeoPoint below = Geodesy.From(centre, 270, 10_000).Point;
        var radar = new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
            null, null, DateTimeOffset.UnixEpoch);
        var inputs = new SarInputs
        {
            CentrePoint = centre, SwathWidthMetres = side, AlongTrackLengthMetres = side,
            OrientationDegrees = args.Length > 6 ? Number(6, 0) : null,
        };

        Say($"{side} m, pixel {pixel} m, {threads} threads, {Environment.ProcessorCount} logical processors, .NET {Environment.Version}");
        Say($"image,resolve_ms,source_ms,mesh_ms,trees_ms,trace_ms,first_rows_ms,total_ms,rays_million,mrays_per_s,calls,in_tracer_ms,check");
        for (int image = 1; image <= images; image++)
        {
            var source = new TimedSource(new TownSource((float)Number(4, 0), Number(5, 0)));
            var tracer = new TimedTracer(new ProcessorRayTracer());
            var sink = new TimedSink();
            var options = new SarOptions
            {
                MaxDegreeOfParallelism = threads, MaxPixels = long.MaxValue, MaxMemoryBytes = long.MaxValue,
            };
            var imager = new SarImager(source, options: options, tracer: tracer);
            long start = Stopwatch.GetTimestamp();
            SarArea area = (await imager.ResolveAsync(inputs, radar).ConfigureAwait(false)).Value;
            long resolved = Stopwatch.GetTimestamp();
            var request = new SarRequest { Area = area, PixelSpacingMetres = pixel };
            if (image == 1)
            {
                SarEstimate estimate = imager.Estimate(request);
                Say($"estimate: {estimate.Rays / 1e6:0.00} million rays, {estimate.MemoryBytes / 1e6:0} MB without the scene");
                resolved = Stopwatch.GetTimestamp();
            }

            await imager.RenderAsync(request, sink).ConfigureAwait(false);
            double trace = Milliseconds(tracer.Ready, sink.Completed);
            Say($"{image},{Milliseconds(start, resolved):0.0},{Milliseconds(source.Asked, source.Given):0.0},{Milliseconds(source.Given, tracer.Asked):0.0},{Milliseconds(tracer.Asked, tracer.Ready):0.0},{trace:0.0},{Milliseconds(tracer.Ready, sink.Begun):0.0},{Milliseconds(resolved, sink.Completed):0.0},{tracer.Rays / 1e6:0.00},{tracer.Rays / 1e3 / trace:0.00},{tracer.Calls},{tracer.InTracer:0},{sink.Check:x16}");
        }

        using Process self = Process.GetCurrentProcess();
        Say($"greatest working set {self.PeakWorkingSet64 / 1e6:0} MB, processor time {self.TotalProcessorTime.TotalSeconds:0.0} s, collections {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");

        double Number(int index, double usual) =>
            index < args.Length ? double.Parse(args[index], CultureInfo.InvariantCulture) : usual;
    }

    private static void Say(FormattableString text) => Console.WriteLine(FormattableString.Invariant(text));

    private static double Milliseconds(long from, long to) => Stopwatch.GetElapsedTime(from, to).TotalMilliseconds;

    private sealed class TimedSource(ISceneSource inner) : ISceneSource
    {
        public long Asked { get; private set; }

        public long Given { get; private set; }

        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct) => inner.GetTerrainAsync(request, ct);

        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct) => inner.GetHeightExtentAsync(request, ct);

        public async ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
        {
            Asked = Stopwatch.GetTimestamp();
            Scene scene = await inner.GetSceneAsync(request, ct).ConfigureAwait(false);
            Given = Stopwatch.GetTimestamp();
            return scene;
        }
    }

    private sealed class TimedTracer(IRayTracer inner) : IRayTracer
    {
        private long _rays;
        private long _calls;
        private long _ticks;

        public string Name => inner.Name;

        public long Asked { get; private set; }

        public long Ready { get; private set; }

        public long Rays => Interlocked.Read(ref _rays);

        public long Calls => Interlocked.Read(ref _calls);

        /// <summary>Milliseconds inside the tracer, all threads together.</summary>
        public double InTracer => Interlocked.Read(ref _ticks) * 1000.0 / Stopwatch.Frequency;

        public async ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct)
        {
            Asked = Stopwatch.GetTimestamp();
            IRayScene scene = await inner.PrepareAsync(geometry, ct).ConfigureAwait(false);
            Ready = Stopwatch.GetTimestamp();
            return new Counted(this, scene);
        }

        private sealed class Counted(TimedTracer owner, IRayScene inner) : IRayScene
        {
            public int PreferredBatchSize => inner.PreferredBatchSize;

            public long SizeBytes => inner.SizeBytes;

            public async ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct)
            {
                Interlocked.Add(ref owner._rays, rays.Length);
                Interlocked.Increment(ref owner._calls);
                long start = Stopwatch.GetTimestamp();
                await inner.TraceAsync(rays, hits, query, ct).ConfigureAwait(false);
                Interlocked.Add(ref owner._ticks, Stopwatch.GetTimestamp() - start);
            }

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }

    /// <summary>Reads every value once, like a writer of files, and keeps a check number of them.</summary>
    private sealed class TimedSink : ISarImageSink
    {
        public long Begun { get; private set; }

        public long Completed { get; private set; }

        public ulong Check { get; private set; } = 0xCBF29CE484222325;

        public ValueTask BeginAsync(SarImageHeader header, CancellationToken ct)
        {
            Begun = Stopwatch.GetTimestamp();
            return default;
        }

        public ValueTask WriteRowsAsync(int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct)
        {
            ulong check = Check;
            foreach (float value in intensity.Span)
            {
                check = (check ^ BitConverter.SingleToUInt32Bits(value)) * 1099511628211;
            }

            Check = check;
            return default;
        }

        public ValueTask CompleteAsync(ProductInfo info, CancellationToken ct)
        {
            Completed = Stopwatch.GetTimestamp();
            return default;
        }

        public ValueTask AbortAsync(Exception reason) => default;
    }
}
