using Xpleria.Xraypro.Core;
using Xunit;

namespace Xpleria.Xraypro.World.Tests;

public sealed class MaritimeTests
{
    private const double North = 54, East = 8;
    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly GeoBounds Everywhere = new(53.5, 7, 54.6, 9.2);

    // Metres east and north of a point, as degrees.
    private static GeoPoint At(double east, double north) =>
        new(North + (north / 111_320), East + (east / (111_320 * Math.Cos(North * Math.PI / 180))));

    private static (double East, double North) Metres(GeoPoint point) => (
        (point.LongitudeDegrees - East) * 111_320 * Math.Cos(North * Math.PI / 180),
        (point.LatitudeDegrees - North) * 111_320);

    private static WaterBody Area(string id, (double, double)[] outline, params (double, double)[][] islands) => new(
        new FeatureId(id), WaterKind.Sea, outline.Select(p => At(p.Item1, p.Item2)),
        islands.Select(ring => ring.Select(p => At(p.Item1, p.Item2))));

    private static (double, double)[] Box(double west, double south, double east, double north) =>
        [(west, south), (east, south), (east, north), (west, north)];

    // Two parts of one water that meet at east 0, a long island, a pier thinner than the grid, and a channel.
    private static readonly WaterBody[] Water =
    [
        Area("a", Box(-6000, -3000, 0, 3000), Box(-3000, -1500, -2500, 1800)),
        Area("b", Box(0, -3000, 6000, 3000), Box(2010, -3000, 2020, 1500)),
        Area("c", Box(6000, -100, 9000, 100)),
    ];

    private static bool OnWater(double east, double north) =>
        (east >= -6000 && east <= 6000 && north >= -3000 && north <= 3000
            && !(east > -3000 && east < -2500 && north > -1500 && north < 1800)
            && !(east > 2010 && east < 2020 && north < 1500))
        || (east >= 6000 && east <= 9000 && north >= -100 && north <= 100);

    private sealed class Map(params WaterBody[] water) : IMapSource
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
            ValueTask.FromResult(new MapData { Water = [.. water] });
    }

    private static RadarWorld World() => new(
        new WorldOptions { Seed = 7, MaritimeTargetsPerSquareKilometre = 0.5, RouteTimeout = TimeSpan.FromMinutes(5) },
        new Map(Water));

    private static async Task<SourceResult<Target>> Vessels(RadarWorld world, params DateTimeOffset[] times) =>
        await world.GetTargetsAsync(
            new TargetQuery(Everywhere, TargetType.Maritime, times, null), TestContext.Current.CancellationToken);

    [Fact]
    public async Task VesselsStayOnWaterAndEveryTripFitsItsPeriod()
    {
        RadarWorld world = World();
        DateTimeOffset[] times = [.. Enumerable.Range(0, 1801).Select(i => Noon.AddSeconds(i * 8))];
        SourceResult<Target> found = await Vessels(world, times);
        Assert.True(found.Items.Length >= 10);

        double farthest = 0;
        bool crossed = false;
        foreach (Target vessel in found.Items)
        {
            Assert.Equal(TargetType.Maritime, vessel.Type);
            for (int i = 0; i < times.Length; i++)
            {
                (double east, double north) = Metres(vessel.States[i].Position.Point);
                Assert.True(OnWater(east, north), $"vessel on land at {east:F0}, {north:F0}");
                if (i > 0)
                {
                    // A trip that did not fit its period would jump to the start of the next one.
                    (double e, double n) = Metres(vessel.States[i - 1].Position.Point);
                    double moved = Math.Sqrt(((east - e) * (east - e)) + ((north - n) * (north - n)));
                    Assert.True(moved <= (15 * 8) + 0.5, $"a jump of {moved:F0} m");
                    crossed |= east > 0 != e > 0;
                    farthest = Math.Max(farthest, moved);
                }
            }
        }

        Assert.True(farthest > 50);
        Assert.True(crossed, "no vessel went from one part of the water into the other");
    }

    [Fact]
    public async Task TheHeadingTurnsEvenlyWhileUnderWay()
    {
        DateTimeOffset[] times = [.. Enumerable.Range(0, 7201).Select(i => Noon.AddSeconds(i))];
        foreach (Target vessel in (await Vessels(World(), times)).Items)
        {
            for (int i = 1; i < times.Length; i++)
            {
                Velocity a = vessel.States[i - 1].Velocity, b = vessel.States[i].Velocity;
                if (a.EastMetresPerSecond != 0 && b.EastMetresPerSecond != 0
                    && Math.Sqrt((b.EastMetresPerSecond * b.EastMetresPerSecond)
                        + (b.NorthMetresPerSecond * b.NorthMetresPerSecond)) > 1.5)
                {
                    double turn = Math.Abs(((vessel.States[i].HeadingDegrees - vessel.States[i - 1].HeadingDegrees + 540) % 360) - 180);

                    // Tight arcs may turn faster than the 3 degrees a second of the open water.
                    Assert.True(turn < 45, $"a turn of {turn:F0} degrees in a second");
                }
            }
        }
    }

    [Fact]
    public async Task TheSameTimeGivesTheSameVesselsInEitherOrder()
    {
        DateTimeOffset later = Noon.AddHours(5);
        RadarWorld first = World(), second = World();
        SourceResult<Target> noon = await Vessels(first, Noon), after = await Vessels(first, later);
        SourceResult<Target> afterFirst = await Vessels(second, later), noonThen = await Vessels(second, Noon);

        Assert.Equal(noon.Items.Select(t => (t.Id, t.States[0])), noonThen.Items.Select(t => (t.Id, t.States[0])));
        Assert.Equal(after.Items.Select(t => (t.Id, t.States[0])), afterFirst.Items.Select(t => (t.Id, t.States[0])));
    }

    [Fact]
    public async Task WithoutWaterThereAreNoVesselsAndANoticeSaysSo()
    {
        var world = new RadarWorld(new WorldOptions(), new Map());

        SourceResult<Target> found = await Vessels(world, Noon);

        Assert.Empty(found.Items);
        Assert.Equal("water.unavailable", Assert.Single(found.Notices).Code);
    }

    [Fact]
    public void WithoutShoreInReachTheNetworkIsTheSameAsWithEveryPlaceTested()
    {
        WaterBody[] sea = [Area("sea", Box(-50_000, -50_000, 50_000, 50_000))];
        var plane = Xpleria.Xraypro.World.Ground.RoadPlane.At(At(0, 0));
        CancellationToken ct = TestContext.Current.CancellationToken;

        var quick = Xpleria.Xraypro.World.Maritime.WaterNetwork.Build(plane, sea, 5_000, ct);
        var tested = Xpleria.Xraypro.World.Maritime.WaterNetwork.Build(plane, sea, 5_000, ct, testWithoutShore: true);
        var shored = Xpleria.Xraypro.World.Maritime.WaterNetwork.Build(plane, Water, 5_000, ct);

        Assert.True(quick.SameAs(tested));
        Assert.False(quick.SameAs(shored));
    }

    [Fact]
    public void APeriodTooShortForATripIsRefused()
    {
        Assert.Throws<ArgumentException>(() => new RadarWorld(
            new WorldOptions { MaritimePeriod = TimeSpan.FromSeconds(299) }));
    }
}
