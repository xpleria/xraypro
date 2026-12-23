using System.Globalization;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.World.Tests;

// Two radar aircraft whose regions overlap in part: neither region lies in the other.
public sealed class OverlapTests
{
    private const double MetresPerDegree = 111_320;

    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly double East = MetresPerDegree * Math.Cos(double.DegreesToRadians(54));

    private static GeoPoint At(double east, double north) => new(54 + (north / MetresPerDegree), 8 + (east / East));

    // Streets every 500 m in the north, the sea in the south.
    private static MapData Coast()
    {
        double[] across = [.. Enumerable.Range(-24, 49).Select(i => i * 500.0)];
        double[] up = [.. Enumerable.Range(1, 24).Select(i => i * 500.0)];
        return new MapData
        {
            Ways =
            [
                .. up.Select((north, i) => Road(i + 1, [.. across.Select(east => At(east, north))])),
                .. across.Select((east, i) => Road(i + 101, [.. up.Select(north => At(east, north))])),
            ],
            Water =
            [
                new WaterBody(
                    new FeatureId("sea"), WaterKind.Sea,
                    [At(-12_000, -12_000), At(12_000, -12_000), At(12_000, 0), At(-12_000, 0)]),
            ],
        };
    }

    private static MapWay Road(int id, GeoPoint[] line) => new()
    {
        Id = new FeatureId(FormattableString.Invariant($"osm:way/{id}")), Kind = MapWayKind.Road,
        Class = "residential", Line = [.. line], Direction = WayDirection.Both,
    };

    private sealed class Map(MapData data) : IMapSource
    {
        public SourceDescriptor Descriptor { get; } = new(new DataCredit
        {
            SourceId = "map",
            AttributionText = "Test data",
            LicenceName = "test",
            LicenceUrl = new Uri("https://example.org/licence"),
            DatasetUrl = new Uri("https://example.org/data"),
            DatasetVersion = "1",
            Duties = LicenceDuties.Attribution,
        });

        public ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct) =>
            ValueTask.FromResult(data);
    }

    private static GeoBounds Region(PlatformState radar)
    {
        GeoPoint centre = radar.Position.Point;
        GeoPoint Edge(double azimuth) => Geodesy.From(centre, azimuth, radar.RegionRadiusMetres!.Value).Point;
        return new GeoBounds(
            Edge(180).LatitudeDegrees, Edge(270).LongitudeDegrees, Edge(0).LatitudeDegrees, Edge(90).LongitudeDegrees);
    }

    private static string[] Shared(SourceResult<Target> found, GeoBounds other) =>
    [
        .. found.Items.Where(t => t.States.Any(s => other.Contains(s.Position.Point))).OrderBy(t => t.Id)
            .Select(t => string.Create(CultureInfo.InvariantCulture, $"{t.Id} {t.Type} {t.Size} {string.Join(';', t.States)}")),
    ];

    [Theory]
    [InlineData(TargetType.Air, 60_000, 100_000)]
    [InlineData(TargetType.Ground, 4_000, 6_000)]
    [InlineData(TargetType.Maritime, 4_000, 6_000)]
    public async Task TwoAircraftSeeTheSameTargetsWhereTheirRegionsOverlap(TargetType type, double aside, double radius)
    {
        var world = new RadarWorld(
            new WorldOptions
            {
                Seed = 3, AirTargetsPerSquareKilometre = 0.005, GroundTargetsPerSquareKilometre = 0.5,
                MaritimeTargetsPerSquareKilometre = 0.2, RouteTimeout = TimeSpan.FromMinutes(5),
            },
            new Map(Coast()));
        world.AddOrUpdate(new RadarPlatform(
            "west", new RacetrackTrajectory(At(-aside, 0), 5_000, 10, 90, 100, 100, Noon), radius));
        world.AddOrUpdate(new RadarPlatform(
            "east", new RacetrackTrajectory(At(aside, 0), 8_000, 10, 0, 100, 100, Noon), radius));

        async Task<(GeoBounds Region, SourceResult<Target> Found)> Seen(string id)
        {
            PlatformState radar = world.GetState(id, Noon);
            GeoBounds region = Region(radar);
            return (region, await world.GetTargetsAsync(
                new TargetQuery(region, type, [Noon, Noon.AddMinutes(3)], radar), TestContext.Current.CancellationToken));
        }

        (GeoBounds west, SourceResult<Target> inWest) = await Seen("west");
        (GeoBounds east, SourceResult<Target> inEast) = await Seen("east");
        string[] fromWest = Shared(inWest, east), fromEast = Shared(inEast, west);

        Assert.NotEmpty(fromWest);
        Assert.Equal(fromWest, fromEast);

        // Each also sees what the other does not.
        Assert.True(inWest.Items.Length > fromWest.Length);
        Assert.True(inEast.Items.Length > fromEast.Length);
    }
}
