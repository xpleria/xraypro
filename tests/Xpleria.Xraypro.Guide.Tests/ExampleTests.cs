using System.Globalization;
using System.Text;
using OsmSharp;
using OsmSharp.Streams;
using OsmSharp.Tags;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Guide.Tests.Examples;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.Ppi;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.World;

namespace Xpleria.Xraypro.Guide.Tests;

/// <summary>The examples of the module pages run and do what the pages say. All data here is made up.</summary>
[Collection("Current folder")]
public sealed class ExampleTests : IDisposable
{
    private readonly string _before = Environment.CurrentDirectory;
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;

    // Some examples read from and write into the current folder.
    public ExampleTests() => Environment.CurrentDirectory = _folder;

    public void Dispose()
    {
        Environment.CurrentDirectory = _before;
        Directory.Delete(_folder, true);
    }

    [Fact]
    public void TheSectorPointsNorthEast()
    {
        Resolved<Scan> scan = ScanInputsExample.Run();
        Assert.Equal(45, scan.Value.Sector.CentreAzimuthDegrees, 1e-9);
        Assert.Equal(30, scan.Value.SpokeCount);
        Assert.Equal("input.defaulted", Assert.Single(scan.Notices).Code);
    }

    [Fact]
    public async Task TheAircraftIsOnItsWayBack()
    {
        (PlatformState state, SourceResult<Target> aircraft) = await WorldExample.RunAsync();
        Assert.Equal(270, state.HeadingDegrees!.Value, 1.0);
        Assert.NotEmpty(aircraft.Items);
    }

    [Fact]
    public async Task ThereIsRain()
    {
        (SpokeSet spokes, int wet) = await WeatherExample.RunAsync();
        Assert.Equal(180, spokes.Spokes.Length);
        Assert.True(wet > 0);
    }

    [Fact]
    public async Task ThereArePlotsAndTracks()
    {
        MtiScan scan = await MtiExample.RunAsync();
        Assert.NotEmpty(scan.Plots);
        Assert.NotEmpty(scan.Tracks);
        Assert.Contains(scan.Info.Notices, notice => notice.Code == "mti.no-terrain");
    }

    [Fact]
    public async Task TheBuildingHidesTheGroundBehindIt()
    {
        (SpokeSet spokes, double[] hidden) = await PpiExample.RunAsync();

        Assert.Equal(360, spokes.Spokes.Length);

        // The radar is 200 m high, the roof 15 m, its far edge at 520 m: the shadow ends at 520 x 200 / 185 = 562 m.
        Assert.NotEmpty(hidden);
        Assert.All(hidden, metres => Assert.InRange(metres, 500, 565));
    }

    [Fact]
    public async Task TheSceneHoldsTheBuildingOfTheMap()
    {
        WriteMap(Path.Combine("data", "region.osm.pbf"));
        WriteHeights(Path.Combine("data", "glo30"), 48, 9, 1.0 / 3600, 110);

        Scene scene = await GeoExample.RunAsync();

        Assert.Single(scene.Solids);
        Assert.Contains("OpenStreetMap", scene.Credits.ToDisplayText(), StringComparison.Ordinal);
        Assert.Contains("COPERNICUS", scene.Credits.ToDisplayText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSecondImageLiesBesideTheFirst()
    {
        var place = new GeoPoint(50, 9);
        Scene scene = Scene.Create(new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)),
            Terrain = GroundGrid.Create(new TerrainLayout(-1000, -1000, 1000, 3, 3), new float[9], new VerticalDatum("example")),
            Credits = CreditSet.None,
        });
        GeoPoint below = Geodesy.From(place, 270, 10_000).Point;
        var radar = new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
            null, null, new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

        (SarArea first, SarArea second) = await SarExample.RunAsync(new FixedSceneSource(scene), radar, place);

        Assert.True(new FileInfo("first.png").Length > 1_000);
        Assert.True(new FileInfo("second.png").Length > 1_000);
        Assert.Equal(first.Series.Geometry, second.Series.Geometry);

        // The right edge of the first is the left edge of the second.
        Assert.InRange(Geodesy.Between(first.Corners.Corners[1], second.Corners.Corners[0]).DistanceMetres, 0, 0.1);
        Assert.InRange(Geodesy.Between(first.Corners.Corners[2], second.Corners.Corners[3]).DistanceMetres, 0, 0.1);
    }

    [Fact]
    public async Task TheServiceAnswersEveryProduct()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        WriteMap("region.osm.pbf");
        WriteHeights("ground", 47.9, 9, 0.0025, 200);
        var elevation = new ElevationTileSource("ground", new ElevationDescriptor(
            Source("ground"), ElevationKind.Ground, ElevationCrs.Wgs84, 278, new VerticalDatum("example"), null));
        var service = new RadarService(new PbfMapSource("region.osm.pbf", Source("map")), [elevation], "cache", 1);
        service.World.AddOrUpdate(new RadarPlatform(
            "radar-1",
            new RacetrackTrajectory(
                new GeoPoint(47.85, 9), 8000, 150, 90, 10_000, 5_000, new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero)),
            200_000));
        Scan scan = Scan.Create(new Sector(0, 90, 0, 60, 0, 20_000), 3);

        SpokeSet weather = await service.WeatherAsync("radar-1", scan, ct);
        MtiScan targets = await service.TargetsAsync("radar-1", TargetType.Air, scan, ct);
        SpokeSet ground = await service.GroundAsync("radar-1", PpiRequest.TallBeam(0, 90, 3, 0, 12_000), ct);
        Assert.Contains(ground.Spokes, spoke => spoke.Blocks.Span.ContainsAnyExcept((ushort)0));
        using var png = new MemoryStream();
        ProductInfo image = await service.ImageAsync(
            "radar-1", new SarInputs { CentrePoint = new GeoPoint(48, 9), SwathWidthMetres = 100 }, 1, png, ct);

        Assert.NotEmpty(weather.Spokes);
        Assert.Contains(targets.Info.Notices, notice => notice.Code == "mti.terrain");
        Assert.True(png.Length > 1_000);
        Assert.Contains("Test data map", image.Credits.ToDisplayText(), StringComparison.Ordinal);

        // 8000 m above the sea, over ground at 400 m.
        PlatformState state = service.World.GetState("radar-1", new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        Assert.Equal(7600, await Heights.AboveGroundAsync(elevation, state, ct), 0.01);
    }

    [Fact]
    public async Task OnlyARefusalThatMayPassIsRepeated()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int calls = 0;
        Task<int> Request(bool mayRetry) => ++calls < 2
            ? throw new DataUnavailableException("example", "not ready", mayRetry)
            : Task.FromResult(calls);

        Assert.Equal(2, await Patience.AskAgainAsync(() => Request(true), ct));
        calls = 0;
        await Assert.ThrowsAsync<DataUnavailableException>(() => Patience.AskAgainAsync(() => Request(false), ct));
        Assert.Equal(1, calls);
    }

    private static SourceDescriptor Source(string id) => new(new DataCredit
    {
        SourceId = id,
        AttributionText = "Test data " + id,
        LicenceName = "test",
        LicenceUrl = new Uri("https://example.org/licence"),
        DatasetUrl = new Uri("https://example.org/data"),
        DatasetVersion = "1",
        Duties = LicenceDuties.Attribution,
    });

    // One building of about 22 x 15 m.
    private static void WriteMap(string path)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
        }

        using FileStream stream = File.Create(path);
        var target = new PBFOsmStreamTarget(stream);
        target.Initialize();
        (double North, double East)[] corners = [(48, 9), (48, 9.0002), (48.0002, 9.0002), (48.0002, 9)];
        for (int i = 0; i < corners.Length; i++)
        {
            target.AddNode(new Node { Id = i + 1, Latitude = corners[i].North, Longitude = corners[i].East, UserName = "u" });
        }

        target.AddWay(new Way { Id = 1, Nodes = [1, 2, 3, 4, 1], Tags = new TagsCollection(new Tag("building", "house")) });
        target.Flush();
        target.Close();
    }

    // Level ground at 400 m: a square of points around a place.
    private static void WriteHeights(string folder, double north, double east, double step, int reach)
    {
        Directory.CreateDirectory(folder);
        var text = new StringBuilder();
        for (int row = -reach; row <= reach; row++)
        {
            for (int column = -reach; column <= reach; column++)
            {
                text.Append(CultureInfo.InvariantCulture, $"{east + (column * step):0.000000000000} {north + (row * step):0.000000000000} 400\n");
            }
        }

        File.WriteAllText(Path.Combine(folder, "tile.xyz"), text.ToString());
    }
}
