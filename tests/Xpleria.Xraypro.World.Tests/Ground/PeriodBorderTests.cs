using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.World.Tests.Ground;

// Where one trip of a vehicle ends and the next begins.
public sealed class PeriodBorderTests
{
    private const double MetresPerDegree = 111_320;

    // The part of the network that nothing leads to starts here.
    private const double Apart = 3_000;

    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Period = TimeSpan.FromSeconds(100);
    private static readonly GeoBounds Area = new(47.9, 8.9, 48.1, 9.1);
    private static readonly double East = MetresPerDegree * Math.Cos(double.DegreesToRadians(48));

    private static GeoPoint At(double east, double north) => new(48 + (north / MetresPerDegree), 9 + (east / East));

    private static double EastOf(TargetState state) => (state.Position.LongitudeDegrees - 9) * East;

    private static double Apartness(TargetState a, TargetState b)
    {
        double east = EastOf(a) - EastOf(b);
        double north = (a.Position.LatitudeDegrees - b.Position.LatitudeDegrees) * MetresPerDegree;
        return Math.Sqrt((east * east) + (north * north));
    }

    private static MapWay Road(int id, WayDirection direction, params GeoPoint[] line) => new()
    {
        Id = new FeatureId(FormattableString.Invariant($"osm:way/{id}")), Kind = MapWayKind.Road,
        Class = "residential", Line = [.. line], Direction = direction,
    };

    // A ring of one-way streets, a street both ways across it that ends blind, and a street that nothing leads to.
    private static MapWay[] Network() =>
    [
        Road(1, WayDirection.Forward, At(0, 0), At(150, 0), At(300, 0), At(300, 150), At(300, 300), At(150, 300), At(0, 300), At(0, 150), At(0, 0)),
        Road(2, WayDirection.Both, At(150, 0), At(150, 150), At(150, 300), At(150, 450), At(150, 600)),
        Road(3, WayDirection.Both, At(Apart, 0), At(Apart + 150, 0), At(Apart + 300, 0)),
    ];

    private sealed class Map : IMapSource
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
            ValueTask.FromResult(new MapData { Ways = [.. Network()] });
    }

    // A new world has empty caches.
    private static RadarWorld World() => new(
        new WorldOptions
        {
            Seed = 3, GroundPeriod = Period, GroundTargetsPerSquareKilometre = 0.2, RouteTimeout = TimeSpan.FromMinutes(5),
        },
        new Map());

    private static async Task<Dictionary<ulong, Target>> Ask(RadarWorld world, params DateTimeOffset[] times) =>
        (await world.GetTargetsAsync(
            new TargetQuery(Area, TargetType.Ground, times, null), TestContext.Current.CancellationToken))
        .Items.ToDictionary(t => t.Id);

    private static bool Drives(TargetState state) => state.Acceleration != default || state.Velocity != default;

    // A trip begins where a waiting vehicle starts to drive; it is looked for to one tick.
    private static async Task<DateTimeOffset?> Border(RadarWorld world, ulong id, IReadOnlyList<TargetState> seconds)
    {
        int start = Enumerable.Range(1, seconds.Count - 1).FirstOrDefault(i => Drives(seconds[i]) && !Drives(seconds[i - 1]));
        if (start == 0)
        {
            return null;
        }

        long waits = Noon.AddSeconds(start - 1).UtcTicks, drives = Noon.AddSeconds(start).UtcTicks;
        while (drives - waits > 1)
        {
            long middle = waits + ((drives - waits) / 2);
            bool there = Drives((await Ask(world, new DateTimeOffset(middle, TimeSpan.Zero)))[id].States[0]);
            (waits, drives) = there ? (waits, middle) : (middle, drives);
        }

        return new DateTimeOffset(drives, TimeSpan.Zero);
    }

    [Fact]
    public async Task AMillisecondBeforeAndAfterABorderAVehicleIsAtTheSamePointInAnyOrder()
    {
        DateTimeOffset[] seconds = [.. Enumerable.Range(0, 600).Select(i => Noon.AddSeconds(i))];
        RadarWorld search = World();
        Dictionary<ulong, Target> vehicles = await Ask(search, seconds);
        int borders = 0;
        bool moved = false;
        foreach ((ulong id, Target vehicle) in vehicles)
        {
            if (await Border(search, id, vehicle.States) is not DateTimeOffset first)
            {
                continue;
            }

            for (int i = 0; i < 4; i++)
            {
                DateTimeOffset border = first + (i * Period);
                DateTimeOffset before = border.AddMilliseconds(-1), after = border.AddMilliseconds(1);
                RadarWorld forward = World(), backward = World();
                TargetState endFirst = (await Ask(forward, before))[id].States[0];
                TargetState startSecond = (await Ask(forward, after))[id].States[0];
                TargetState startFirst = (await Ask(backward, after))[id].States[0];
                TargetState endSecond = (await Ask(backward, before))[id].States[0];

                Assert.InRange(Apartness(endFirst, startSecond), 0, 0.001);
                Assert.Equal(startSecond, startFirst);
                Assert.Equal(endFirst, endSecond);
                moved |= Apartness(endFirst, (await Ask(World(), border - Period))[id].States[0]) > 100;
                borders++;
            }
        }

        Assert.True(borders >= 20, $"borders {borders}");
        Assert.True(moved, "no vehicle ended a trip elsewhere than it began");
    }

    [Fact]
    public async Task NoVehicleGetsFromOnePartOfTheNetworkToAnotherThatNoRoadLeadsTo()
    {
        Dictionary<ulong, Target> vehicles = await Ask(
            World(), [.. Enumerable.Range(0, 1_500).Select(i => Noon.AddSeconds(i))]);

        bool[] apart = [.. vehicles.Values.Select(v => EastOf(v.States[0]) > Apart - 1)];
        Assert.Contains(true, apart);
        Assert.Contains(false, apart);
        Assert.All(vehicles.Values, v => Assert.All(
            v.States, s => Assert.Equal(EastOf(v.States[0]) > Apart - 1, EastOf(s) > Apart - 1)));
        Assert.Contains(vehicles.Values, v => EastOf(v.States[0]) > Apart - 1 && v.States.Any(Drives));
    }
}
