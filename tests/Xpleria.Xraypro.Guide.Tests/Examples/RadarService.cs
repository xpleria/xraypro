using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Scenes;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.Ppi;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Output;
using Xpleria.Xraypro.Weather;
using Xpleria.Xraypro.World;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

#region example
/// <summary>Create it once, when the application starts, and use it for all requests.</summary>
public sealed class RadarService
{
    private readonly WeatherRadar _weather;
    private readonly MtiRadar _targets;
    private readonly SarImager _images;
    private readonly PpiRadar _ground;

    public RadarService(IMapSource map, IReadOnlyList<IElevationSource> elevation, string cacheFolder, ulong seed)
    {
        World = new RadarWorld(new WorldOptions { Seed = seed }, map);
        var scenes = new GeoSceneSource(map, elevation, props: World, cacheFolder: cacheFolder);
        _weather = new WeatherRadar(new WeatherField(new WeatherFieldOptions { Seed = seed }), World);
        _targets = new MtiRadar(World, World, scenes);
        _images = new SarImager(scenes, World, new SarOptions { MaxConcurrentImages = 1, MaxMemoryBytes = 2_000_000_000 });
        _ground = new PpiRadar(scenes, World);
    }

    /// <summary>Add and remove the radar aircraft here.</summary>
    public RadarWorld World { get; }

    public async Task<SpokeSet> WeatherAsync(string aircraft, Scan scan, CancellationToken ct) =>
        await _weather.ScanAsync(new WeatherRequest { PlatformId = aircraft, Scan = scan }, ct);

    public async Task<MtiScan> TargetsAsync(string aircraft, TargetType type, Scan scan, CancellationToken ct) =>
        await _targets.ScanAsync(new MtiRequest { PlatformId = aircraft, Type = type, Scan = scan }, ct);

    public async Task<SpokeSet> GroundAsync(string aircraft, Scan scan, CancellationToken ct) =>
        await _ground.ScanAsync(new PpiRequest { PlatformId = aircraft, Scan = scan }, ct);

    public async Task<ProductInfo> ImageAsync(
        string aircraft, SarInputs inputs, double pixelSpacingMetres, Stream png, CancellationToken ct)
    {
        Resolved<SarArea> area = await _images.ResolveAsync(inputs, aircraft, ct: ct);
        return await _images.RenderAsync(
            new SarRequest { Area = area.Value, PixelSpacingMetres = pixelSpacingMetres }, new PngWriter(png), ct);
    }
}
#endregion
