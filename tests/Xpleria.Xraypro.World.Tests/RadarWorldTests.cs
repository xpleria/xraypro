using System.Globalization;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.World.Air;
using Xpleria.Xraypro.World.Flight;

namespace Xpleria.Xraypro.World.Tests;

public sealed class RadarWorldTests
{
    private const double Gravity = 9.80665;

    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static double Turned(double from, double to) => Math.IEEERemainder(to - from, 360);

    private static RadarWorld World(ulong seed = 3) => new(new WorldOptions { Seed = seed });

    private static async Task<SourceResult<Target>> Ask(RadarWorld world, GeoBounds area, params DateTimeOffset[] times) =>
        await world.GetTargetsAsync(
            new TargetQuery(area, TargetType.Air, times, null), TestContext.Current.CancellationToken);

    private static string[] Text(IEnumerable<Target> targets) =>
    [
        .. targets.Select(t => string.Create(
            CultureInfo.InvariantCulture, $"{t.Id} {t.Size} {string.Join(';', t.States)}")),
    ];

    // Samples a path or loop finely across several rounds: no jump in position, heading or speed.
    private static void Continuous(Func<double, TargetState> at, double seconds, double speed, double radius)
    {
        const double step = 0.5;
        double turnLimit = speed / radius * step * 180 / Math.PI;
        TargetState before = at(0);
        for (double t = step; t <= seconds; t += step)
        {
            TargetState now = at(t);
            double moved = Geodesy.Between(before.Position.Point, now.Position.Point).DistanceMetres;

            // The plane of a long loop stretches distances across the direction to its centre by up to 0.05 %.
            Assert.InRange(moved, speed * step * 0.998, speed * step * 1.002);

            // North turns a little along the way, by less than a thousandth of a degree in half a second here.
            Assert.InRange(Math.Abs(Turned(before.HeadingDegrees, now.HeadingDegrees)), 0, turnLimit + 0.003);
            double ground = Math.Sqrt(Math.Pow(now.Velocity.EastMetresPerSecond, 2)
                + Math.Pow(now.Velocity.NorthMetresPerSecond, 2));
            Assert.Equal(speed, ground, speed * 1e-9);

            // The velocity says where the target goes.
            double azimuth = Geodesy.Between(before.Position.Point, now.Position.Point).StartAzimuthDegrees;
            Assert.InRange(Math.Abs(Turned(azimuth, before.HeadingDegrees)), 0, turnLimit + 0.003);
            Assert.Equal(
                (now.Position.HeightMetres - before.Position.HeightMetres) / step,
                (now.Velocity.UpMetresPerSecond + before.Velocity.UpMetresPerSecond) / 2, 0.01);
            before = now;
        }
    }

    private static TargetState State(PlatformState state) =>
        new(state.Position, state.Velocity!.Value, default, state.HeadingDegrees!.Value);

    [Fact]
    public void ARacetrackIsContinuousAlsoWhereItCloses()
    {
        var centre = new GeoPoint(48, 9);
        var track = new RacetrackTrajectory(centre, 5_000, 150, 30, 20_000, 4_000, Noon);
        double length = 40_000 + (2 * Math.PI * 4_000);

        Assert.Equal(length / 150, track.Period.TotalSeconds, 1e-6);
        Continuous(t => State(track.At(Noon.AddSeconds(t - 100))), (2 * length / 150) + 200, 150, 4_000);

        // In the middle of the first leg the centre lies abeam to the right, one radius away.
        PlatformState start = track.At(Noon);
        GroundPath back = Geodesy.Between(start.Position.Point, centre);
        Assert.Equal(4_000, back.DistanceMetres, 1.0);
        Assert.Equal(30, start.HeadingDegrees!.Value, 0.1);
        Assert.Equal(120, back.StartAzimuthDegrees, 0.1);
    }

    [Fact]
    public void WaypointsAreFlownAsALoopWithRoundedCorners()
    {
        GeoPoint corner = new(48, 9);
        GeoPoint east = Geodesy.From(corner, 90, 40_000).Point, north = Geodesy.From(corner, 0, 30_000).Point;
        var route = new WaypointTrajectory([corner, east, north], 3_000, 100, 3_000, Noon);

        // A triangle of 30, 40 and 50 km: an arc saves twice the cut legs and adds radius times the turn.
        double turns = 2 * Math.PI, cuts = 3_000 * (Math.Tan(Math.PI / 4)
            + Math.Tan((Math.PI - Math.Atan2(3, 4)) / 2) + Math.Tan((Math.PI - Math.Atan2(4, 3)) / 2));
        double length = 120_000 - (2 * cuts) + (3_000 * turns);
        Assert.Equal(length / 100, route.Period.TotalSeconds, length / 100 * 0.001);

        Continuous(t => State(route.At(Noon.AddSeconds(t))), route.Period.TotalSeconds * 1.2, 100, 3_000);
    }

    [Fact]
    public void ALegTooShortForItsArcsIsRefused()
    {
        GeoPoint corner = new(48, 9);
        GeoPoint[] points = [corner, Geodesy.From(corner, 90, 5_000).Point, Geodesy.From(corner, 0, 5_000).Point];

        Assert.Throws<ArgumentException>(() => new WaypointTrajectory(points, 3_000, 100, 4_000, Noon));
        Assert.Throws<ArgumentException>(() => new WaypointTrajectory(points[..2], 3_000, 100, 100, Noon));
        Assert.Throws<ArgumentException>(() => new RacetrackTrajectory(corner, 3_000, 0, 0, 1_000, 1_000, Noon));
    }

    [Theory]
    [InlineData(48)]
    [InlineData(-65)]
    public void AirTargetsFlyLoopsWithoutAJump(double latitude)
    {
        var cells = new AirCells(new WorldOptions { Seed = 11 });
        AirTarget[] targets =
        [
            .. cells.Near(new GeoBounds(latitude, 179, latitude + 2, -179), 0)
                .SelectMany(c => cells.Targets(c.Band, c.Column)).Take(12),
        ];
        Assert.NotEmpty(targets);

        foreach (AirTarget target in targets)
        {
            double radius = target.Speed * target.Speed / (Gravity * Math.Tan(25 * Math.PI / 180));
            double round = target.Path.Length / target.Speed;
            DateTimeOffset from = Noon;
            Continuous(t => target.At(from.AddSeconds(t)), Math.Min(round * 1.05, 4_000), target.Speed, radius);

            // Across the point where the loop closes, and each corner of it, at the same fineness.
            double closing = Closing(target);
            Continuous(t => target.At(Noon.AddSeconds(closing - 60 + t)), 120, target.Speed, radius);
        }
    }

    // Seconds after noon at which the target passes the start of its path: found by the distance along it.
    private static double Closing(AirTarget target)
    {
        PathPoint start = target.Path.At(0);
        double round = target.Path.Length / target.Speed, best = 0, nearest = double.MaxValue;
        for (double step = 10, from = 0, to = round; step > 0.01; step /= 10, from = best - (10 * step), to = best + (10 * step))
        {
            for (double t = from; t <= to; t += step)
            {
                double away = Geodesy.Between(start.Point, target.At(Noon.AddSeconds(t)).Position.Point).DistanceMetres;
                if (away < nearest)
                {
                    (nearest, best) = (away, t);
                }
            }
        }

        Assert.InRange(nearest, 0, target.Speed * 0.1);
        return best;
    }

    [Fact]
    public void ACircleAndARoundedPolygonCloseWithoutAGap()
    {
        var centre = new GeoPoint(10, 20);
        foreach (FlightPath path in new[]
        {
            FlightPath.Circle(centre, 8_000, true),
            FlightPath.Circle(centre, 8_000, false),
            FlightPath.Rounded(centre, [(20_000, 0), (0, 25_000), (-15_000, 0), (0, -30_000)], 5_000)!,
        })
        {
            for (double at = 0; at < path.Length; at += path.Length / 997)
            {
                PathPoint here = path.At(at), next = path.At(at + 1);
                Assert.Equal(1, Geodesy.Between(here.Point, next.Point).DistanceMetres, 0.01);
            }

            PathPoint before = path.At(path.Length - 0.5), after = path.At(path.Length + 0.5);
            Assert.Equal(1, Geodesy.Between(before.Point, after.Point).DistanceMetres, 0.01);
            Assert.InRange(Math.Abs(Turned(before.HeadingDegrees, after.HeadingDegrees)), 0, 0.02);
        }
    }

    [Fact]
    public async Task TheNumberOfTargetsFollowsTheDensity()
    {
        // 10 by 10 degrees at 45 N hold about 1,112 km x 787 km; at 0.0005 per km2 that is about 437.
        SourceResult<Target> result = await Ask(World(), new GeoBounds(40, 0, 50, 10), Noon);

        Assert.InRange(result.Items.Length, 370, 510);
        Assert.Equal(result.Items.Length, result.Items.Select(t => t.Id).Distinct().Count());
        Assert.All(result.Items, t =>
        {
            TargetState state = Assert.Single(t.States);
            Assert.InRange(state.Position.LatitudeDegrees, 40, 50);
            Assert.InRange(state.Position.HeightMetres, 1_500, 11_500);
        });
    }

    [Fact]
    public async Task ASmallAreaHoldsTheSameTargetsAsALargeOne()
    {
        RadarWorld world = World();
        var small = new GeoBounds(47.5, 8.5, 48.5, 10);
        DateTimeOffset[] times = [Noon, Noon.AddMinutes(10)];

        SourceResult<Target> near = await Ask(world, small, times);
        SourceResult<Target> wide = await Ask(world, new GeoBounds(20, -30, 70, 50), times);

        Assert.NotEmpty(near.Items);
        Assert.Equal(
            Text(wide.Items.Where(t => t.States.Any(s => small.Contains(s.Position.Point)))),
            Text(near.Items));
    }

    [Fact]
    public async Task AircraftDoNotChangeTheWorldOrEachOther()
    {
        RadarWorld world = World();
        world.AddOrUpdate(new RadarPlatform(
            "first", new RacetrackTrajectory(new GeoPoint(48, 9), 5_000, 150, 90, 20_000, 4_000, Noon), 150_000));
        var area = new GeoBounds(47, 8, 49, 10);
        PlatformState first = world.GetState("first", Noon);
        string[] targets = Text((await Ask(world, area, Noon)).Items);
        Assert.NotEmpty(targets);
        Assert.Equal("first", first.PlatformId);
        Assert.Equal(150_000, first.RegionRadiusMetres);

        foreach (double latitude in new[] { 48.2, 10.0 })
        {
            world.AddOrUpdate(new RadarPlatform(
                "second",
                new RacetrackTrajectory(new GeoPoint(latitude, 9.3), 8_000, 200, 0, 0, 5_000, Noon), 100_000));
            Assert.Equal(first, world.GetState("first", Noon));
            Assert.Equal(targets, Text((await Ask(world, area, Noon)).Items));
        }

        Assert.True(world.Remove("second"));
        Assert.False(world.Remove("second"));
        Assert.Equal(first, world.GetState("first", Noon));
        Assert.Equal(targets, Text((await Ask(world, area, Noon)).Items));
        Assert.Throws<InvalidRequestException>(() => world.GetState("second", Noon));
    }

    [Fact]
    public async Task TheSameQuestionHasTheSameAnswerInAnyOrderAndFromSeveralThreads()
    {
        (GeoBounds Area, DateTimeOffset Time)[] questions =
        [
            .. Enumerable.Range(0, 40).Select(i => (
                new GeoBounds(40 + (i % 7), 5 + (i % 5), 42 + (i % 7), 8 + (i % 5)), Noon.AddMinutes(i * 37 % 200))),
        ];
        RadarWorld world = World();
        var expected = new List<string[]>();
        foreach ((GeoBounds area, DateTimeOffset time) in questions)
        {
            expected.Add(Text((await Ask(world, area, time)).Items));
        }

        RadarWorld other = World();
        for (int i = questions.Length - 1; i >= 0; i--)
        {
            Assert.Equal(expected[i], Text((await Ask(other, questions[i].Area, questions[i].Time)).Items));
        }

        SourceResult<Target>[] together = await Task.WhenAll(
            questions.Select(q => Task.Run(() => Ask(world, q.Area, q.Time))));
        Assert.Equal(expected.SelectMany(e => e), together.SelectMany(r => Text(r.Items)));
        Assert.NotEqual(
            expected[0], Text((await Ask(World(4), questions[0].Area, questions[0].Time)).Items));
    }

    [Fact]
    public async Task WhatIsNotThereIsSaidOrRefused()
    {
        RadarWorld world = World();
        CancellationToken ct = TestContext.Current.CancellationToken;
        var area = new GeoBounds(47, 8, 49, 10);

        SourceResult<Target> ground = await world.GetTargetsAsync(
            new TargetQuery(area, TargetType.Ground, [Noon], null), ct);
        Assert.Empty(ground.Items);
        Assert.Equal("roads.unavailable", Assert.Single(ground.Notices).Code);
        SourceResult<Target> vessels = await world.GetTargetsAsync(
            new TargetQuery(area, TargetType.Maritime, [Noon], null), ct);
        Assert.Equal("targets.unsupported", Assert.Single(vessels.Notices).Code);
        SourceResult<Prop> props = await world.GetPropsAsync(area, ct);
        Assert.Equal("map.unavailable", Assert.Single(props.Notices).Code);

        await Assert.ThrowsAsync<InvalidRequestException>(
            async () => await world.GetTargetsAsync(new TargetQuery(area, default, [Noon], null), ct));
        await Assert.ThrowsAsync<InvalidRequestException>(
            async () => await world.GetTargetsAsync(new TargetQuery(area, TargetType.Air, [], null), ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await world.GetTargetsAsync(
            new TargetQuery(area, TargetType.Air, [Noon], null), new CancellationToken(true)));

        Assert.Throws<ArgumentException>(() => new RadarWorld(new WorldOptions { BankAngleDegrees = 0 }));
        Assert.Throws<ArgumentException>(() => new RadarWorld(new WorldOptions { AirTargetsPerSquareKilometre = 1 }));
        Assert.Throws<ArgumentException>(() => world.AddOrUpdate(new RadarPlatform(
            "x", new RacetrackTrajectory(new GeoPoint(0, 0), 1, 1, 0, 1, 1, Noon), 0)));
    }
}
