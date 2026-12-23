using Xpleria.Xraypro.Core;
using Xunit;

namespace Xpleria.Xraypro.World.Tests;

/// <summary>Rows of the design page "Testing" for the radar world.</summary>
public sealed class TestingPageRowTests
{
    private const double MetresPerDegree = 111_320;
    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly double East = MetresPerDegree * Math.Cos(48 * Math.PI / 180);

    private static GeoPoint At(double east, double north) => new(48 + (north / MetresPerDegree), 9 + (east / East));

    [Fact]
    public async Task AWaitingVehicleIsOneTargetAndNoPropStandsWithinIt()
    {
        // The usual limit of 30 s is too short for the whole suite on a busy machine.
        var world = new RadarWorld(
            new WorldOptions { Seed = 3, GroundTargetsPerSquareKilometre = 8, RouteTimeout = TimeSpan.FromMinutes(5) },
            new Streets());
        var area = new GeoBounds(
            At(0, -900).LatitudeDegrees, At(-900, 0).LongitudeDegrees, At(0, 900).LatitudeDegrees, At(900, 0).LongitudeDegrees);
        CancellationToken ct = TestContext.Current.CancellationToken;
        SourceResult<Target> targets = await world.GetTargetsAsync(new TargetQuery(area, TargetType.Ground, [Noon], null), ct);
        SourceResult<Prop> props = await world.GetPropsAsync(area, ct);

        Assert.Equal(targets.Items.Length, targets.Items.Select(target => target.Id).Distinct().Count());
        Target[] waiting = [.. targets.Items.Where(target =>
            target.States[0].Velocity is { EastMetresPerSecond: 0, NorthMetresPerSecond: 0 })];
        Assert.NotEmpty(waiting);
        int near = 0;
        foreach (Target vehicle in waiting)
        {
            (double sine, double cosine) = Math.SinCos(double.DegreesToRadians(vehicle.States[0].HeadingDegrees));
            foreach (Prop prop in props.Items)
            {
                double east = (prop.Position.LongitudeDegrees - vehicle.States[0].Position.LongitudeDegrees) * East;
                double north = (prop.Position.LatitudeDegrees - vehicle.States[0].Position.LatitudeDegrees) * MetresPerDegree;
                if (Math.Abs(east) + Math.Abs(north) > 40)
                {
                    continue;
                }

                near++;
                double along = (east * sine) + (north * cosine), across = (east * cosine) - (north * sine);
                Assert.False(
                    Math.Abs(along) <= vehicle.Size.LengthMetres / 2 && Math.Abs(across) <= vehicle.Size.WidthMetres / 2,
                    FormattableString.Invariant($"a prop {along:F1} m along and {across:F1} m across a waiting vehicle"));
            }
        }

        // There are parked cars near the waiting vehicles, so the check above had something to find.
        Assert.True(near > 0);
    }

    // Residential streets every 200 m with a node every 100 m.
    private sealed class Streets : IMapSource
    {
        private readonly MapWay[] _streets;

        public Streets()
        {
            double[] places = [.. Enumerable.Range(-10, 21).Select(i => i * 200.0)];
            double[] nodes = [.. Enumerable.Range(-20, 41).Select(i => i * 100.0)];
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
            ValueTask.FromResult(new MapData { Ways = layers.HasFlag(MapLayers.Roads) ? [.. _streets] : [] });

        private static MapWay Street(int id, IEnumerable<GeoPoint> line) => new()
        {
            Id = new FeatureId(FormattableString.Invariant($"way/{id}")),
            Kind = MapWayKind.Road,
            Class = "residential",
            Line = [.. line],
            Direction = WayDirection.Both,
        };
    }
}
