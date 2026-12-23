using System.Diagnostics;
using System.Globalization;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Output;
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
    /// north of the middle it stands, the direction of the picture's upper edge in degrees (left out or "-": that of the
    /// radar), and what happens with the image: "sink" (usual) only reads it, "png" writes a file to nowhere, "memory"
    /// returns it, "live" also measures the memory in use (slow; with one thread it can be compared with the estimate),
    /// "cancel" gives each image up 250 ms later than the one before.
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
            OrientationDegrees = args.Length > 6 && args[6] != "-" ? Number(6, 0) : null,
        };
        string mode = args.Length > 7 ? args[7] : "sink";

        Say($"{side} m, pixel {pixel} m, {threads} threads, {Environment.ProcessorCount} logical processors, .NET {Environment.Version}");
        Say($"image,resolve_ms,source_ms,mesh_ms,trees_ms,trace_ms,first_rows_ms,total_ms,rays_million,mrays_per_s,calls,in_tracer_ms,check");
        for (int image = 1; image <= images; image++)
        {
            var source = new TimedSource(new TownSource((float)Number(4, 0), Number(5, 0)));
            var tracer = new TimedTracer(new ProcessorRayTracer(), mode == "live");
            var sink = new TimedSink(mode == "png" ? new PngWriter(Stream.Null) : null);
            var options = new SarOptions
            {
                MaxDegreeOfParallelism = threads, MaxPixels = long.MaxValue,
                MaxMemoryBytes = mode == "memory" ? new SarOptions().MaxMemoryBytes : long.MaxValue,
            };
            var imager = new SarImager(source, options: options, tracer: tracer);
            long start = Stopwatch.GetTimestamp();
            SarArea area = (await imager.ResolveAsync(inputs, radar).ConfigureAwait(false)).Value;
            long resolved = Stopwatch.GetTimestamp();
            var request = new SarRequest { Area = area, PixelSpacingMetres = pixel };
            if (image == 1)
            {
                SarEstimate estimate = imager.Estimate(request);
                Say($"estimate: {estimate.Rays / 1e6:0.00} million rays, {estimate.MemoryBytes / 1e6:0} MB without the scene, {estimate.InMemoryBytes / 1e6:0} MB in memory");
                resolved = Stopwatch.GetTimestamp();
            }

            if (mode == "cancel")
            {
                await CancelAsync(imager, request, sink, image * 250).ConfigureAwait(false);
                continue;
            }

            long live = mode == "live" ? GC.GetTotalMemory(true) : 0;
            if (mode == "memory")
            {
                SarImage whole = await imager.RenderAsync(request).ConfigureAwait(false);
                await sink.WriteRowsAsync(0, whole.Intensity, whole.Mask, default).ConfigureAwait(false);
                await sink.CompleteAsync(whole.Info, default).ConfigureAwait(false);
            }
            else
            {
                await imager.RenderAsync(request, sink).ConfigureAwait(false);
            }

            if (mode == "live")
            {
                Say($"live memory: scene {(tracer.LiveReady - live) / 1e6:0} MB, greatest while tracing {(tracer.LiveMost - live) / 1e6:0} MB");
            }

            Say($"allocated while the scene is prepared: {(tracer.Allocated - source.Allocated) / 1e6:0} MB");
            double trace = Milliseconds(tracer.Ready, sink.Completed);
            Say($"{image},{Milliseconds(start, resolved):0.0},{Milliseconds(source.Asked, source.Given):0.0},{Milliseconds(source.Given, tracer.Asked):0.0},{Milliseconds(tracer.Asked, tracer.Ready):0.0},{trace:0.0},{Milliseconds(tracer.Ready, sink.Begun):0.0},{Milliseconds(resolved, sink.Completed):0.0},{tracer.Rays / 1e6:0.00},{tracer.Rays / 1e3 / trace:0.00},{tracer.Calls},{tracer.InTracer:0},{sink.Check:x16}");
        }

        using Process self = Process.GetCurrentProcess();
        Say($"greatest working set {self.PeakWorkingSet64 / 1e6:0} MB, processor time {self.TotalProcessorTime.TotalSeconds:0.0} s, collections {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");

        double Number(int index, double usual) =>
            index < args.Length ? double.Parse(args[index], CultureInfo.InvariantCulture) : usual;
    }

    private static async Task CancelAsync(SarImager imager, SarRequest request, ISarImageSink sink, int after)
    {
        using var stop = new CancellationTokenSource();
        Task<ProductInfo> work = imager.RenderAsync(request, sink, stop.Token);
        await Task.WhenAny(work, Task.Delay(after)).ConfigureAwait(false);
        long asked = Stopwatch.GetTimestamp();
        await stop.CancelAsync().ConfigureAwait(false);
        try
        {
            await work.ConfigureAwait(false);
            Say($"after {after} ms: finished before");
        }
        catch (OperationCanceledException)
        {
            Say($"after {after} ms: ended within {Milliseconds(asked, Stopwatch.GetTimestamp()):0.0} ms");
        }
    }

    private static void Say(FormattableString text) => Console.WriteLine(FormattableString.Invariant(text));

    private static double Milliseconds(long from, long to) => Stopwatch.GetElapsedTime(from, to).TotalMilliseconds;

    private sealed class TimedSource(ISceneSource inner) : ISceneSource
    {
        public long Asked { get; private set; }

        public long Given { get; private set; }

        public long Allocated { get; private set; }

        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct) => inner.GetTerrainAsync(request, ct);

        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct) => inner.GetHeightExtentAsync(request, ct);

        public async ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
        {
            Asked = Stopwatch.GetTimestamp();
            Scene scene = await inner.GetSceneAsync(request, ct).ConfigureAwait(false);
            Allocated = GC.GetTotalAllocatedBytes();
            Given = Stopwatch.GetTimestamp();
            return scene;
        }
    }

    private sealed class TimedTracer(IRayTracer inner, bool live) : IRayTracer
    {
        private const int CallsPerLook = 200;
        private readonly Lock _look = new();
        private long _rays;
        private long _calls;
        private long _ticks;

        public string Name => inner.Name;

        public long Asked { get; private set; }

        public long Ready { get; private set; }

        public long Rays => Interlocked.Read(ref _rays);

        public long Calls => Interlocked.Read(ref _calls);

        public long Allocated { get; private set; }

        /// <summary>Memory in use when the scene is ready.</summary>
        public long LiveReady { get; private set; }

        /// <summary>Greatest memory in use while rays are traced.</summary>
        public long LiveMost { get; private set; }

        /// <summary>Milliseconds inside the tracer, all threads together.</summary>
        public double InTracer => Interlocked.Read(ref _ticks) * 1000.0 / Stopwatch.Frequency;

        public async ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct)
        {
            Allocated = GC.GetTotalAllocatedBytes();
            Asked = Stopwatch.GetTimestamp();
            IRayScene scene = await inner.PrepareAsync(geometry, ct).ConfigureAwait(false);
            Ready = Stopwatch.GetTimestamp();
            LiveReady = live ? GC.GetTotalMemory(true) : 0;
            return new Counted(this, scene);
        }

        private void Look()
        {
            if (live)
            {
                lock (_look)
                {
                    LiveMost = Math.Max(LiveMost, GC.GetTotalMemory(true));
                }
            }
        }

        private sealed class Counted(TimedTracer owner, IRayScene inner) : IRayScene
        {
            public int PreferredBatchSize => inner.PreferredBatchSize;

            public long SizeBytes => inner.SizeBytes;

            public async ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct)
            {
                Interlocked.Add(ref owner._rays, rays.Length);
                if (Interlocked.Increment(ref owner._calls) % CallsPerLook == 0)
                {
                    owner.Look();
                }

                long start = Stopwatch.GetTimestamp();
                await inner.TraceAsync(rays, hits, query, ct).ConfigureAwait(false);
                Interlocked.Add(ref owner._ticks, Stopwatch.GetTimestamp() - start);
            }

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }

    /// <summary>Reads every value once, like a writer of files, and keeps a check number of them.</summary>
    private sealed class TimedSink(ISarImageSink? next = null) : ISarImageSink
    {
        public long Begun { get; private set; }

        public long Completed { get; private set; }

        public ulong Check { get; private set; } = 0xCBF29CE484222325;

        public ValueTask BeginAsync(SarImageHeader header, CancellationToken ct)
        {
            Begun = Stopwatch.GetTimestamp();
            return next?.BeginAsync(header, ct) ?? default;
        }

        public ValueTask WriteRowsAsync(int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct)
        {
            ulong check = Check;
            foreach (float value in intensity.Span)
            {
                check = (check ^ BitConverter.SingleToUInt32Bits(value)) * 1099511628211;
            }

            Check = check;
            return next?.WriteRowsAsync(firstRow, intensity, mask, ct) ?? default;
        }

        public async ValueTask CompleteAsync(ProductInfo info, CancellationToken ct)
        {
            if (next is not null)
            {
                await next.CompleteAsync(info, ct).ConfigureAwait(false);
            }

            Completed = Stopwatch.GetTimestamp();
        }

        public ValueTask AbortAsync(Exception reason) => next?.AbortAsync(reason) ?? default;
    }
}
