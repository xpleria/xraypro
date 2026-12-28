using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Scenes;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.Ppi;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Demo;
using Xpleria.Xraypro.Sar.Tracing;
using Xpleria.Xraypro.World;

namespace Xpleria.Xraypro.Demo;

internal enum DataState
{
    None,
    Preparing,
    Ready,
    Failed,
}

/// <summary>The map and terrain files of the person who runs the demo, opened in the background.</summary>
internal sealed class MapFiles(string? folder, string cache, ILogger logger, IRayTracer? tracer = null)
{
    public const string Missing = "No map data. The README says which files to download and how to name their folder.";

    private volatile Loaded? _loaded;

    public DataState State { get; private set; } = string.IsNullOrEmpty(folder) ? DataState.None : DataState.Preparing;

    public string Message { get; private set; } = string.IsNullOrEmpty(folder) ? Missing : "Map data are being prepared.";

    /// <summary>The radar over the map, or an answer that says why there is none yet.</summary>
    public Loaded Require() => _loaded ?? throw new DataUnavailableException("map", Message, State == DataState.Preparing);

    /// <summary>Opens the files. The first time sorts the map, which takes minutes.</summary>
    public async Task LoadAsync(Func<IMapSource, RadarWorld> createWorld, CancellationToken ct)
    {
        if (State == DataState.None)
        {
            return;
        }

        try
        {
            Message = "Reading the terrain files. The first time this takes a while.";
            DataFolder data = await Task.Run(() => DataFolder.OpenAsync(folder!, cache, ct), ct);
            Message = "Sorting the map. The first time this takes several minutes.";
            await data.Map.PrepareAsync(ct);
            RadarWorld world = createWorld(data.Map);
            var terrain = new GeoSceneSource(data.Map, data.Elevation, cacheFolder: cache);
            var scenes = new GeoSceneSource(data.Map, data.Elevation, props: world, cacheFolder: cache);
            _loaded = new Loaded(data.Map, world, new MtiRadar(world, world, terrain), new SarImager(scenes, tracer: tracer, targets: world), new PpiRadar(scenes, world), data.Elevation);
            (State, Message) = (DataState.Ready, "Map data are ready.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The program is closing.
        }
        catch (Exception error)
        {
            logger.LogError(error, "The map data could not be opened.");
            (State, Message) = (DataState.Failed, error is ArgumentException
                ? error.Message
                : "The map data could not be read. The program's console says more.");
        }
    }

    internal sealed record Loaded(IMapSource Map, RadarWorld World, MtiRadar Mti, SarImager Imager, PpiRadar Ppi, IReadOnlyList<IElevationSource> Elevation);
}
