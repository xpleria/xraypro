using System.Collections.Concurrent;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Demo;
using Xpleria.Xraypro.Sar.Output;

namespace Xpleria.Xraypro.Demo;

/// <summary>Radar images as jobs: one is made at a time, the others wait; finished ones are dropped after a while.</summary>
internal sealed class SarJobs(MapFiles data, ILogger logger, CancellationToken closing) : IDisposable
{
    private const double PixelMetres = 1;
    private const double DistanceMetres = 10_000;
    private const double HeightMetres = 3_000;
    private const double SpeedMetresPerSecond = 100;
    private const int KeptImages = 5;
    private static readonly TimeSpan KeptFor = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<Guid, Job> _jobs = new();
    private readonly SemaphoreSlim _turn = new(1);

    public Job Start(GeoPoint place, double lookDegrees, double sizeMetres, DateTimeOffset time)
    {
        MapFiles.Loaded loaded = data.Require();
        if (sizeMetres is not (>= 200 and <= 3_000))
        {
            throw new InvalidRequestException("size", "a side of 200 to 3000 metres is expected.");
        }

        if (lookDegrees is not (>= 0 and < 360))
        {
            throw new InvalidRequestException("look", "a direction from 0 to below 360 degrees is expected.");
        }

        Forget();
        var job = new Job(CancellationTokenSource.CreateLinkedTokenSource(closing));
        _jobs[job.Id] = job;
        _ = Task.Run(() => RunAsync(job, loaded, place, lookDegrees, sizeMetres, time));
        return job;
    }

    public Job? Find(Guid id) => _jobs.GetValueOrDefault(id);

    public void Dispose() => _turn.Dispose();

    private async Task RunAsync(
        Job job, MapFiles.Loaded loaded, GeoPoint place, double look, double size, DateTimeOffset time)
    {
        CancellationToken ct = job.Cancel.Token;
        bool mine = false;
        try
        {
            await _turn.WaitAsync(ct);
            mine = true;
            while (true)
            {
                try
                {
                    job.Update("running", "Preparing the scene…");
                    await RenderAsync(job, loaded, place, look, size, time, ct);
                    break;
                }
                catch (DataUnavailableException error) when (error.MayRetry)
                {
                    job.Update("running", "Still preparing. Trying again in a moment…");
                    await Task.Delay(TimeSpan.FromSeconds(3), ct);
                }
            }

            job.Update("done", "The radar image is ready.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            job.Update("cancelled", "Cancelled.");
        }
        catch (XrayproException error)
        {
            job.Update("failed", error.Message);
        }
        catch (Exception error)
        {
            logger.LogError(error, "A radar image failed.");
            job.Update("failed", "Something went wrong. The program's console says more.");
        }
        finally
        {
            job.Finished = DateTimeOffset.UtcNow;
            if (mine)
            {
                _turn.Release();
            }
        }
    }

    private static async Task RenderAsync(
        Job job, MapFiles.Loaded loaded, GeoPoint place, double look, double size, DateTimeOffset time,
        CancellationToken ct)
    {
        PlatformState radar = Radar(place, look, time);
        Resolved<SarArea> area = await loaded.Imager.ResolveAsync(
            new SarInputs { CentrePoint = place, SwathWidthMetres = size, AlongTrackLengthMetres = size }, radar, ct);

        using var picture = new MemoryStream();
        var sink = new ProgressSink(new MarksSink(new PngWriter(picture, new PngOptions())), job);
        ProductInfo info = await loaded.Imager.RenderAsync(
            new SarRequest { Area = area.Value, PixelSpacingMetres = PixelMetres, MeasurementSeed = 1 }, sink, ct);

        ImageGrid grid = sink.Header!.Grid;
        var map = await loaded.Map.GetFeaturesAsync(GeoBounds.From(grid.Corners.Corners), MapLayers.All, ct);
        job.Result = new Result(
            picture.ToArray(), MapDrawing.Draw(map, grid), info.Credits.ToDisplayText(),
            [.. area.Notices.Concat(info.Notices).Select(notice => notice.Text).Distinct()]);
    }

    // The radar stands opposite the direction in which it looks, well to the side of the place. It flies past with the
    // place on its right: without a speed the image would have no moving vehicles.
    internal static PlatformState Radar(GeoPoint place, double look, DateTimeOffset time)
    {
        GeoPoint below = Geodesy.From(place, (look + 180) % 360, DistanceMetres).Point;
        double course = (look - 90) * Math.PI / 180;
        return new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, HeightMetres, VerticalReference.MeanSeaLevel),
            new Velocity(SpeedMetresPerSecond * Math.Sin(course), SpeedMetresPerSecond * Math.Cos(course), 0), null, time);
    }

    // Images take memory: the oldest finished jobs go first, and every job goes after a while.
    private void Forget()
    {
        Job[] finished = [.. _jobs.Values.Where(job => job.Finished is not null).OrderByDescending(job => job.Finished)];
        foreach (Job job in finished.Where((job, i) => i >= KeptImages - 1 || DateTimeOffset.UtcNow - job.Finished > KeptFor))
        {
            _jobs.TryRemove(job.Id, out _);
            job.Cancel.Dispose();
        }
    }

    internal sealed class Job(CancellationTokenSource cancel)
    {
        public Guid Id { get; } = Guid.NewGuid();

        public CancellationTokenSource Cancel { get; } = cancel;

        public string State { get; private set; } = "waiting";

        public string Message { get; private set; } = "Waiting for the image before it…";

        // The share of the rows that are written, from 0 to 1.
        public double Done { get; set; }

        public Result? Result { get; set; }

        public DateTimeOffset? Finished { get; set; }

        public void Update(string state, string message) => (State, Message) = (state, message);
    }

    internal sealed record Result(byte[] Image, string Map, string Credits, IReadOnlyList<string> Notices);

    private sealed class ProgressSink(ISarImageSink next, Job job) : ISarImageSink
    {
        private int _columns;
        private int _rows;

        public SarImageHeader? Header { get; private set; }

        public ValueTask BeginAsync(SarImageHeader header, CancellationToken ct)
        {
            (Header, _columns, _rows) = (header, header.Columns, header.Rows);
            job.Update("running", "Computing the image…");
            return next.BeginAsync(header, ct);
        }

        public ValueTask WriteRowsAsync(
            int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct)
        {
            job.Done = (double)(firstRow + (intensity.Length / _columns)) / _rows;
            return next.WriteRowsAsync(firstRow, intensity, mask, ct);
        }

        public ValueTask CompleteAsync(ProductInfo info, CancellationToken ct) => next.CompleteAsync(info, ct);

        public ValueTask AbortAsync(Exception reason) => next.AbortAsync(reason);
    }
}
