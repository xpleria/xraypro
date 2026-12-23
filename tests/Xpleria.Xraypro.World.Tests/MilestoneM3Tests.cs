using System.Text.Json;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.Weather;
using Xunit;

namespace Xpleria.Xraypro.World.Tests;

// Milestone M3: two radar aircraft with overlapping regions, and a hundred requests of every kind, give the same
// results in any order. The map is made up: a grid of streets and, north of it, an area of water.
public sealed class MilestoneM3Tests
{
    private const double MetresPerDegree = 111_320;
    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly double East = MetresPerDegree * Math.Cos(48 * Math.PI / 180);

    private static GeoPoint At(double east, double north) => new(48 + (north / MetresPerDegree), 9 + (east / East));

    internal sealed class Map : IMapSource
    {
        private readonly MapWay[] _streets;
        private readonly WaterBody _water = new(
            new FeatureId("water"), WaterKind.Sea,
            [At(-12_000, 9_000), At(12_000, 9_000), At(12_000, 25_000), At(-12_000, 25_000)], []);

        public Map()
        {
            double[] places = [.. Enumerable.Range(-16, 33).Select(i => i * 500.0)];
            double[] nodes = [.. Enumerable.Range(-32, 65).Select(i => i * 250.0)];
            _streets =
            [
                .. places.Select((north, i) => Street(i + 1, nodes.Select(east => At(east, north)))),
                .. places.Select((east, i) => Street(i + 101, nodes.Select(north => At(east, north)))),
            ];
        }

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
            ValueTask.FromResult(new MapData
            {
                Ways = layers.HasFlag(MapLayers.Roads) ? [.. _streets] : [],
                Water = layers.HasFlag(MapLayers.Water) ? [_water] : [],
            });

        private static MapWay Street(int id, IEnumerable<GeoPoint> line) => new()
        {
            Id = new FeatureId(FormattableString.Invariant($"way/{id}")),
            Kind = MapWayKind.Road,
            Class = "residential",
            Line = [.. line],
            Direction = WayDirection.Both,
        };
    }

    // A weather seed with rain over the place at noon, so that the scans have something to show.
    private static readonly ulong RainSeed = (ulong)Enumerable.Range(0, 10_000).First(seed =>
        new WeatherField(new WeatherFieldOptions { Seed = (ulong)seed })
            .IntensityAt(new GeoPosition(48, 9, 1_500, VerticalReference.MeanSeaLevel), Noon) > 0.05f);

    private sealed class Session
    {
        private readonly RadarWorld _world;
        private readonly MtiRadar _mti;
        private readonly WeatherRadar _weather;

        public Session(long cacheBytes)
        {
            _world = new RadarWorld(
                new WorldOptions
                {
                    Seed = 3,
                    AirTargetsPerSquareKilometre = 0.01,
                    GroundTargetsPerSquareKilometre = 0.2,
                    MaritimeTargetsPerSquareKilometre = 0.2,
                    MaritimeCellMetres = 10_000,
                    MaritimeReachMetres = 8_000,
                    MaxCachedRoadBytes = cacheBytes,
                    MaxCachedRouteBytes = cacheBytes,
                    MaxCachedWaterBytes = cacheBytes,
                    RouteTimeout = TimeSpan.FromMinutes(5),
                },
                new Map());
            foreach ((string id, double east, double heading) in new[] { ("one", -5_000.0, 0.0), ("two", 5_000.0, 90.0) })
            {
                _world.AddOrUpdate(new RadarPlatform(
                    id, new RacetrackTrajectory(At(east, 4_000), 5_000, 100, heading, 3_000, 2_000, Noon), 20_000));
            }

            _mti = new MtiRadar(_world, _world, options: new MtiOptions { FalseAlarmsPerScan = 2 });
            _weather = new WeatherRadar(new WeatherField(new WeatherFieldOptions { Seed = RainSeed }), _world);
        }

        // Request number i: what it is, how much it found, and everything it answered.
        public async Task<(string Kind, int Found, string Answer)> AskAsync(int i, CancellationToken ct)
        {
            string aircraft = i / 7 % 2 == 0 ? "one" : "two";
            DateTimeOffset time = Noon.AddSeconds(i * 17);
            var type = (TargetType)((i % 7 % 3) + 1);
            switch (i % 7)
            {
                case < 3:
                    GeoPoint below = _world.GetState(aircraft, time).Position.Point;
                    var area = new GeoBounds(
                        below.LatitudeDegrees - 0.12, below.LongitudeDegrees - 0.15,
                        below.LatitudeDegrees + 0.12, below.LongitudeDegrees + 0.15);
                    SourceResult<Target> found = await _world.GetTargetsAsync(
                        new TargetQuery(area, type, [time, time.AddSeconds(30)], null), ct);
                    return ($"{type} targets", found.Items.Length, JsonSerializer.Serialize(found));
                case 3:
                    SpokeSet spokes = await _weather.ScanAsync(
                        new WeatherRequest
                        {
                            PlatformId = aircraft,
                            Time = time,
                            Scan = Scan.Create(new Sector(i * 30 % 360, 60, -10, 10, 0, 20_000), 3),
                        },
                        ct);
                    int wet = spokes.Spokes.Sum(spoke => spoke.Blocks.ToArray().Count(value => value > 0));
                    return ("weather", wet, JsonSerializer.Serialize(spokes));
                default:
                    var kind = (TargetType)(i % 7 - 3);
                    MtiScan scan = await _mti.ScanAsync(
                        new MtiRequest
                        {
                            PlatformId = aircraft,
                            Time = time,
                            Type = kind,
                            Scan = Scan.Create(new Sector(0, 360, 0, 180, 0, 20_000), 2),
                            MeasurementSeed = (ulong)i,
                        },
                        ct);
                    return ($"MTI {kind}", scan.Tracks.Count, JsonSerializer.Serialize(scan));
            }
        }
    }

    [Fact]
    public async Task AHundredMixedRequestsGiveTheSameResultsInAnyOrder()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var inOrder = new (string Kind, int Found, string Answer)[100];
        var one = new Session(64L << 20);
        for (int i = 0; i < inOrder.Length; i++)
        {
            inOrder[i] = await one.AskAsync(i, ct);
        }

        // Every kind of request found something, so that the comparison compares something.
        Assert.Equal(7, inOrder.Select(r => r.Kind).Distinct().Count());
        Assert.All(inOrder.GroupBy(r => r.Kind), kind => Assert.True(kind.Sum(r => r.Found) > 0, kind.Key));

        int[] order = [.. Enumerable.Range(0, inOrder.Length)];
        new Random(1).Shuffle(order);
        var shuffled = new Session(64L << 20);
        foreach (int i in order)
        {
            Same(inOrder[i], (await shuffled.AskAsync(i, ct)).Answer, i, "another order");
        }

        // All at once, and with nothing kept between requests.
        var atOnce = new Session(0);
        var answers = await Task.WhenAll(order.Select(i => Task.Run(() => atOnce.AskAsync(i, ct), ct)));
        for (int n = 0; n < order.Length; n++)
        {
            Same(inOrder[order[n]], answers[n].Answer, order[n], "all at once, nothing kept");
        }
    }

    private static void Same((string Kind, int Found, string Answer) expected, string answer, int i, string how) =>
        Assert.True(expected.Answer == answer, $"request {i} ({expected.Kind}), {how}: another answer");
}
