using System.Globalization;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.World.Tests.Ground;

// Places are in metres east and north of a point, so that the expected distances follow from the input.
public sealed class GroundTargetsTests
{
    private const double MetresPerDegree = 111_320;
    private const double Residential = 11;

    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly GeoBounds Everywhere = new(47.5, 8.3, 48.5, 9.7);
    private static readonly double East = MetresPerDegree * Math.Cos(double.DegreesToRadians(48));

    private static GeoPoint At(double east, double north) => new(48 + (north / MetresPerDegree), 9 + (east / East));

    private static (double East, double North) Metres(TargetState state) => (
        (state.Position.LongitudeDegrees - 9) * East, (state.Position.LatitudeDegrees - 48) * MetresPerDegree);

    private static double Speed(TargetState state) => Math.Sqrt(
        Math.Pow(state.Velocity.EastMetresPerSecond, 2) + Math.Pow(state.Velocity.NorthMetresPerSecond, 2));

    private static MapWay Road(int id, params GeoPoint[] line) => Road(id, WayDirection.Both, false, line);

    private static MapWay Road(int id, WayDirection direction, bool tunnel, params GeoPoint[] line) => new()
    {
        Id = new FeatureId(FormattableString.Invariant($"osm:way/{id}")), Kind = MapWayKind.Road,
        Class = "residential", Line = [.. line], Direction = direction, Tunnel = tunnel,
    };

    // Streets every 500 m, 8 km to each side, with a node every 250 m.
    private static MapWay[] Grid()
    {
        double[] places = [.. Enumerable.Range(-16, 33).Select(i => i * 500.0)];
        double[] nodes = [.. Enumerable.Range(-32, 65).Select(i => i * 250.0)];
        return
        [
            .. places.Select((north, i) => Road(i + 1, [.. nodes.Select(east => At(east, north))])),
            .. places.Select((east, i) => Road(i + 101, [.. nodes.Select(north => At(east, north))])),
        ];
    }

    private sealed class Map(params MapWay[] ways) : IMapSource
    {
        private readonly Lock _lock = new();

        // The number of requests answered; one beyond it does not end until it is cancelled.
        public int Answers { get; set; } = int.MaxValue;

        public int Answered { get; private set; }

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

        public async ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct)
        {
            bool answer;
            lock (_lock)
            {
                answer = Answered < Answers;
                Answered += answer ? 1 : 0;
            }

            if (!answer)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return new MapData { Ways = [.. ways] };
        }
    }

    // The usual limit of 30 s is too short for the whole suite on a busy machine.
    private static readonly TimeSpan Patient = TimeSpan.FromMinutes(5);

    private static RadarWorld World(Map map, WorldOptions? options = null) =>
        new(options ?? new WorldOptions { Seed = 3, RouteTimeout = Patient }, map);

    private static async Task<SourceResult<Target>> Ask(RadarWorld world, GeoBounds area, params DateTimeOffset[] times) =>
        await world.GetTargetsAsync(
            new TargetQuery(area, TargetType.Ground, times, null), TestContext.Current.CancellationToken);

    private static string[] Text(IEnumerable<Target> targets) =>
    [
        .. targets.Select(t => string.Create(
            CultureInfo.InvariantCulture, $"{t.Id} {t.Size} {string.Join(';', t.States)}")),
    ];

    private static DateTimeOffset[] Seconds(int count) => [.. Enumerable.Range(0, count).Select(i => Noon.AddSeconds(i))];

    [Fact]
    public async Task VehiclesDriveOnTheRoadsWithoutAJumpFromPeriodToPeriod()
    {
        // The shortest period: every vehicle starts a new trip each 100 s.
        var options = new WorldOptions { Seed = 3, GroundPeriod = TimeSpan.FromSeconds(100), RouteTimeout = Patient };
        SourceResult<Target> found = await Ask(World(new Map(Grid()), options), Everywhere, Seconds(450));

        Assert.True(found.Items.Length > 20, $"items {found.Items.Length}");
        bool moved = false, waited = false;
        foreach (Target target in found.Items)
        {
            Assert.True(target.StandsOnGround);
            for (int i = 0; i < target.States.Count; i++)
            {
                TargetState state = target.States[i];
                (double east, double north) = Metres(state);
                double offRoad = Math.Min(
                    Math.Abs(Math.IEEERemainder(east, 500)), Math.Abs(Math.IEEERemainder(north, 500)));
                Assert.InRange(offRoad, 0, 0.1);
                Assert.Equal(0, state.Position.HeightMetres);
                Assert.InRange(Speed(state), 0, Residential * 1.01);
                moved |= Speed(state) > 10;
                waited |= Speed(state) == 0;
                if (i > 0)
                {
                    (double fromEast, double fromNorth) = Metres(target.States[i - 1]);
                    Assert.InRange(
                        Math.Abs(east - fromEast) + Math.Abs(north - fromNorth), 0, Residential * 1.01 * Math.Sqrt(2));
                }
            }
        }

        Assert.True(moved, "none moved");
        Assert.True(waited, "none waited");
    }

    [Fact]
    public async Task TheSameTripsComeInAnyOrderFromAnyThreadAndWithoutTheCaches()
    {
        (GeoBounds Area, DateTimeOffset Time)[] questions =
        [
            (Everywhere, Noon), (Everywhere, Noon.AddMinutes(20)), (new GeoBounds(47.98, 8.98, 48.02, 9.02), Noon.AddHours(3)),
            (Everywhere, Noon.AddDays(-400)), (new GeoBounds(48, 9, 48.05, 9.05), Noon.AddSeconds(1)),
        ];
        var map = new Map(Grid());
        RadarWorld world = World(map);
        var expected = new List<string[]>();
        foreach ((GeoBounds area, DateTimeOffset time) in questions)
        {
            expected.Add(Text((await Ask(world, area, time)).Items));
        }

        RadarWorld other = World(map, new WorldOptions { Seed = 3, MaxCachedRoadBytes = 0, RouteTimeout = Patient });
        for (int i = questions.Length - 1; i >= 0; i--)
        {
            Assert.Equal(expected[i], Text((await Ask(other, questions[i].Area, questions[i].Time)).Items));
        }

        RadarWorld shared = World(map);
        SourceResult<Target>[] together = await Task.WhenAll(
            questions.Select(q => Task.Run(() => Ask(shared, q.Area, q.Time))));
        Assert.Equal(expected.SelectMany(e => e), together.SelectMany(r => Text(r.Items)));
        Assert.NotEmpty(expected[0]);
        Assert.NotEqual(expected[0], expected[1]);
    }

    [Fact]
    public async Task ARepeatedOrLaterRequestBuildsNoNetworkThoughNoneIsKept()
    {
        var map = new Map(Grid());
        RadarWorld large = World(map);
        RadarWorld small = World(map, new WorldOptions { Seed = 3, MaxCachedRoadBytes = 0, RouteTimeout = Patient });
        DateTimeOffset later = Noon.AddMinutes(20);

        string[] first = Text((await Ask(small, Everywhere, Noon)).Items);
        (long Cells, long Nodes) built = small.RoadsLoaded;
        string[] again = Text((await Ask(small, Everywhere, Noon)).Items);
        // One period on, every vehicle is on its next trip.
        string[] next = Text((await Ask(small, Everywhere, later)).Items);

        Assert.True(built.Cells > 1, $"cells {built.Cells}");
        Assert.Equal(built, small.RoadsLoaded);
        Assert.Equal(Text((await Ask(large, Everywhere, Noon)).Items), first);
        Assert.Equal(first, again);
        Assert.Equal(Text((await Ask(large, Everywhere, later)).Items), next);
    }

    [Fact]
    public async Task AOneWayRingIsDrivenOneWayRound()
    {
        // Anticlockwise: east, north, west, south.
        GeoPoint[] corners = [At(0, 0), At(1_000, 0), At(1_000, 1_000), At(0, 1_000), At(0, 0)];
        MapWay ring = Road(1, WayDirection.Forward, false, corners);

        SourceResult<Target> found = await Ask(World(new Map(ring)), Everywhere, Seconds(1_300));

        var headings = new HashSet<int>();
        foreach (TargetState state in found.Items.SelectMany(t => t.States).Where(s => Speed(s) > 1))
        {
            (double east, double north) = Metres(state);
            int side = (int)Math.Round(state.HeadingDegrees / 90) % 4;
            headings.Add(side);
            (double expected, double actual) = side switch
            {
                1 => (0.0, north), 0 => (1_000.0, east), 3 => (1_000.0, north), _ => (0.0, east),
            };
            Assert.Equal(expected, actual, 1.0);
        }

        Assert.Equal(4, headings.Count);
    }

    [Fact]
    public async Task OnAOneWayRoadWithoutAWayBackNobodyTurnsRound()
    {
        MapWay road = Road(1, WayDirection.Forward, false, At(0, 0), At(200, 0), At(400, 0));

        SourceResult<Target> found = await Ask(World(new Map(road)), Everywhere, Seconds(1_300));

        Assert.NotEmpty(found.Items);
        Assert.All(found.Items.SelectMany(target => target.States), state => Assert.Equal(0, Speed(state)));
    }

    [Theory]
    [InlineData(39_526, true)]
    [InlineData(39_528, false)]
    public async Task APointIsReachedUpToExactlyTheShareOfThePeriod(int units, bool drives)
    {
        // A road due north of so many units of 1e-7 degrees at 11 m/s: 40,000 ms or 40,002 ms, with 40,000 ms allowed.
        var road = Road(1, new GeoPoint(48, 9), new GeoPoint(48 + (units * 1e-7), 9));
        var options = new WorldOptions { Seed = 3, GroundPeriod = TimeSpan.FromSeconds(100), RouteTimeout = Patient };

        SourceResult<Target> found = await Ask(World(new Map(road), options), Everywhere, Seconds(1_000));

        Assert.NotEmpty(found.Items);
        Assert.Equal(drives, found.Items.Any(t => t.States.Any(s => Speed(s) > 0)));
    }

    [Fact]
    public async Task AVehicleInATunnelIsNotReturned()
    {
        MapWay[] road =
        [
            Road(1, At(-1_500, 0), At(-500, 0)), Road(2, WayDirection.Both, true, At(-500, 0), At(0, 0), At(500, 0)),
            Road(3, At(500, 0), At(1_500, 0)),
        ];
        RadarWorld world = World(new Map(road));

        var numbers = new HashSet<int>();
        for (int second = 0; second < 2_400; second += 10)
        {
            SourceResult<Target> found = await Ask(world, Everywhere, Noon.AddSeconds(second));
            numbers.Add(found.Items.Length);
            Assert.All(found.Items, t => Assert.True(Math.Abs(Metres(t.States[0]).East) >= 499.9));
        }

        // Some drive through it: at times fewer are seen.
        Assert.True(numbers.Count > 1);
    }

    [Fact]
    public async Task AfterTheTimeLimitANewAttemptGoesOnWhereTheFirstEnded()
    {
        var area = new GeoBounds(47.9, 8.9, 48.1, 9.1);
        RadarWorld untouched = World(new Map(Grid()));
        string[] expected = Text((await Ask(untouched, area, Noon)).Items);
        var map = new Map(Grid()) { Answers = 3 };
        RadarWorld world = World(map, new WorldOptions { Seed = 3, RouteTimeout = TimeSpan.FromSeconds(3) });

        DataUnavailableException refused = await Assert.ThrowsAsync<DataUnavailableException>(() => Ask(world, area, Noon));
        Assert.True(IsTimeLimit(refused));

        // On a busy machine the limit can stop later attempts too. Each one goes on where the last one stopped.
        map.Answers = int.MaxValue;
        SourceResult<Target>? found = null;
        for (int attempt = 1; found is null; attempt++)
        {
            try
            {
                found = await Ask(world, area, Noon);
            }
            catch (DataUnavailableException again) when (IsTimeLimit(again) && attempt < 10)
            {
            }
        }

        Assert.Equal(expected, Text(found.Items));

        // No cell was finished twice. The requests to the map do not show that: the limit can stop a cell between the
        // answer of the map and its end, and that cell is rightly read again.
        Assert.Equal(untouched.RoadsLoaded, world.RoadsLoaded);

        static bool IsTimeLimit(DataUnavailableException error) => error.SourceId == "world.routes" && error.MayRetry;
    }

    // The street at the north 0 is one bridge or one tunnel, and faster than the others, so that vehicles use it. A vehicle
    // that turns into it or out of it is marked for 20 m around the corner, one that only crosses it is not.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnABridgeOrInATunnelAndCloseToItTheRoadIsNotOnTheTerrain(bool tunnel)
    {
        var options = new WorldOptions
        {
            Seed = 3, GroundPeriod = TimeSpan.FromMinutes(10), GroundTargetsPerSquareKilometre = 1, RouteTimeout = Patient,
        };

        SourceResult<Target> found = await Ask(World(new Map(Streets(!tunnel, tunnel)), options), Everywhere, Seconds(200));

        (int on, int near, int crossing) = (0, 0, 0);
        foreach (Target target in found.Items)
        {
            for (int i = 0; i < target.States.Count; i++)
            {
                TargetState state = target.States[i];
                double distance = Math.Abs(Metres(state).North);
                if (state.RoadLeavesTerrain)
                {
                    Assert.InRange(distance, 0, 20.1);
                }

                if (IsOnTheStreet(state))
                {
                    on++;
                    Assert.True(state.RoadLeavesTerrain);
                }
                else if (distance < 19.9 && Speed(state) > 3)
                {
                    // Within 3 s, on the same trip.
                    TargetState[] around = [.. target.States.Skip(i - 3).Take(Math.Min(i, 3) + 4)];
                    bool turns = around.All(s => Speed(s) > 3) && around.Any(IsOnTheStreet);
                    near += turns ? 1 : 0;
                    crossing += state.RoadLeavesTerrain ? 0 : 1;
                    Assert.True(state.RoadLeavesTerrain || !turns);
                }
            }
        }

        Assert.Equal(tunnel, on == 0);
        Assert.True((tunnel || near > 0) && crossing > 0, $"on {on}, near {near}, crossing {crossing}");
        Assert.Contains(found.Items, target => target.States.Any(state => state.RoadLeavesTerrain));
        if (!tunnel)
        {
            // A bridge changes nothing else.
            SourceResult<Target> plain = await Ask(World(new Map(Streets(false, false)), options), Everywhere, Seconds(200));
            Assert.All(plain.Items, target => Assert.All(target.States, state => Assert.False(state.RoadLeavesTerrain)));
            Assert.Equal(Text(plain.Items), Text(found.Items.Select(target => target with
            {
                States = [.. target.States.Select(state => state with { RoadLeavesTerrain = false })],
            })));
        }

        static MapWay[] Streets(bool bridge, bool tunnel)
        {
            MapWay[] ways = Grid();
            MapWay street = ways[16];
            ways[16] = new MapWay
            {
                Id = street.Id, Kind = street.Kind, Class = "primary", Line = street.Line, Direction = street.Direction,
                Bridge = bridge, Tunnel = tunnel,
            };
            return ways;
        }

        static bool IsOnTheStreet(TargetState state) => Math.Abs(Metres(state).North) < 0.1
            && Math.Abs(state.Velocity.EastMetresPerSecond) > 0.1 && Math.Abs(state.Velocity.NorthMetresPerSecond) < 0.01;
    }

    [Fact]
    public async Task WhatCannotBeIsSaidOrRefused()
    {
        SourceResult<Target> none = await Ask(World(new Map()), Everywhere, Noon);
        Assert.Empty(none.Items);
        Assert.Contains(none.Notices, n => n.Code == "roads.unavailable");

        RadarWorld world = World(new Map(Grid()));
        Assert.Equal(3, ((ITargetSource)world).Seeds.Count);
        Assert.Contains((await Ask(world, Everywhere, Noon)).Credits, c => c.SourceId == "map");

        Assert.Throws<ArgumentException>(
            () => new RadarWorld(new WorldOptions { GroundPeriod = TimeSpan.FromSeconds(99) }));
        _ = new RadarWorld(new WorldOptions { GroundPeriod = TimeSpan.FromSeconds(100) });
    }
}
