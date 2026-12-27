using System.Globalization;
using System.Text.Json;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Mti.Tests;

public sealed class MtiRadarTests
{
    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly GeoPoint Below = new(48, 9);

    private static PlatformState Radar(double height = 5_000, double eastSpeed = 0, double? region = null) =>
        new(Position(Below, height), new Velocity(eastSpeed, 0, 0), 90, Noon) { RegionRadiusMetres = region };

    private static GeoPosition Position(GeoPoint point, double height) =>
        new(point.LatitudeDegrees, point.LongitudeDegrees, height, VerticalReference.MeanSeaLevel);

    // A target at a ground distance and direction from the point below the radar, moving on a course.
    private static Target Target(
        ulong id, double azimuth, double distance, double speed, double course, double height = 0,
        TargetType type = TargetType.Ground)
    {
        GeoPoint point = Geodesy.From(Below, azimuth, distance).Point;
        (double sin, double cos) = Math.SinCos(course * Math.PI / 180);
        return new Target(id, type, new TargetSize(5, 2, 2),
        [
            new TargetState(Position(point, height), new Velocity(speed * sin, speed * cos, 0), default, course),
        ]);
    }

    private static Scan Scan(double maximum = 100_000, double centre = 0, double opening = 360, double beam = 2) =>
        Core.Scan.Create(new Sector(centre, opening, 0, 180, 0, maximum), beam);

    private static MtiRequest Request(
        TargetType type = TargetType.Ground, PlatformState? radar = null, Scan? scan = null, ulong seed = 0) =>
        new() { Type = type, Radar = radar ?? Radar(), Scan = scan ?? Scan(), MeasurementSeed = seed };

    private static MtiOptions Certain() => new()
    {
        Ground = new MtiProfile(1, 10, 0.1, 2),
        ExposeTargetIds = true,
    };

    private static async Task<MtiScan> Run(MtiRequest request, MtiOptions? options, params Target[] targets) =>
        await new MtiRadar(new Source(targets), options: options)
            .ScanAsync(request, TestContext.Current.CancellationToken);

    private sealed class Source(Target[] targets) : ITargetSource
    {
        public IReadOnlyList<SeedUse> Seeds => [];

        public ValueTask<SourceResult<Target>> GetTargetsAsync(TargetQuery query, CancellationToken ct) =>
            ValueTask.FromResult(new SourceResult<Target>(
                [.. targets.Where(t => query.Area.Contains(t.States[0].Position.Point))], new CreditSet([]), []));
    }

    [Fact]
    public async Task AnAircraftHighAboveTheRadarNearTheRegionsEdgeIsNotLost()
    {
        // 99.9 km on the ground and 10.5 km higher: 100.45 km of slant range, beyond the edge's 100.005 km.
        MtiScan scan = await Run(
            Request(TargetType.Air, Radar(1_000, region: 100_000), Scan(maximum: 200_000)), Certain() with { Air = new MtiProfile(1, 10, 0.1, 2) },
            Target(1, 0, 99_900, 200, 180, 11_500, TargetType.Air));

        Assert.Single(scan.Plots);
    }

    [Theory]
    [InlineData(TargetType.Air)]
    [InlineData(TargetType.Ground)]
    [InlineData(TargetType.Maritime)]
    public async Task AScanReturnsItsOwnKindOfTargetOnly(TargetType type)
    {
        Target[] all =
        [
            Target(1, 0, 20_000, 100, 180, 3_000, TargetType.Air),
            Target(2, 0, 21_000, 100, 180, 0, TargetType.Ground),
            Target(3, 0, 22_000, 100, 180, 0, TargetType.Maritime),
        ];

        MtiScan scan = await Run(Request(type), null, all);

        Assert.Equal((ulong)type, Assert.Single(scan.Tracks).Number);
        Assert.Equal(type, scan.Tracks[0].Type);
        Assert.Equal(TrackOrigin.Simulation, scan.Tracks[0].Origin);
        Assert.Equal(type, scan.Type);
    }

    [Fact]
    public async Task ATargetCrossingTheLineOfSightHasATrackAndNoPlot()
    {
        MtiScan scan = await Run(Request(), Certain(), Target(1, 0, 20_000, 30, 90));

        Assert.Empty(scan.Plots);
        Track track = Assert.Single(scan.Tracks);
        Assert.Equal(30, track.GroundSpeedMetresPerSecond, 1e-9);
        Assert.Equal(90, track.CourseDegrees, 1e-9);
    }

    // At speed 0 the sign of the zeros is all that is left of the velocity; the course is the heading.
    [Theory]
    [InlineData(TargetType.Ground, false, false)]
    [InlineData(TargetType.Ground, false, true)]
    [InlineData(TargetType.Ground, true, false)]
    [InlineData(TargetType.Ground, true, true)]
    [InlineData(TargetType.Maritime, false, true)]
    public async Task ATargetThatStandsAfterDrivingEastStillHeadsEast(TargetType type, bool minusEast, bool minusNorth)
    {
        double east = minusEast ? -0.0 : 0.0, north = minusNorth ? -0.0 : 0.0;
        var standing = new Target(1, type, new TargetSize(5, 2, 2),
        [
            new TargetState(
                Position(Geodesy.From(Below, 0, 20_000).Point, 0), new Velocity(east, north, 0), default, 90),
        ]);

        MtiScan scan = await Run(Request(type), Certain(), standing);

        Track track = Assert.Single(scan.Tracks);
        Assert.Equal(0, track.GroundSpeedMetresPerSecond);
        Assert.Equal(90, track.CourseDegrees, 1e-9);
    }

    [Theory]
    [InlineData(180, 0)]
    [InlineData(0, 0)]
    [InlineData(180, 100)]
    [InlineData(0, 100)]
    public async Task ApproachingAndRecedingCountAlikeWhetherTheRadarFliesOrNot(double course, double radarSpeed)
    {
        MtiScan scan = await Run(
            Request(radar: Radar(eastSpeed: radarSpeed)), Certain(), Target(1, 0, 20_000, 5, course));

        // 20 km away and 5 km below, plus the Earth's curvature of 31 m. The target is level where it is, so
        // seen from the radar its velocity also dips by the angle 20 km / 6,371 km.
        double expected = 5 * (20_000 + (5_031 * 20_000.0 / 6_371_000))
            / Math.Sqrt((20_000.0 * 20_000) + (5_031.0 * 5_031));
        Assert.Equal(course == 180 ? expected : -expected,
            Assert.Single(scan.Plots).LineOfSightSpeedMetresPerSecond, 0.002);
    }

    [Fact]
    public async Task APlotIsTheTargetWithTheErrorsOfItsProfile()
    {
        Target[] targets = [.. Enumerable.Range(0, 2_000).Select(i => Target((ulong)i + 1, i * 0.18, 30_000, 30, i * 0.18))];

        MtiScan scan = await Run(Request(), Certain() with { Ground = new MtiProfile(0.9, 10, 0.1, 2) }, targets);

        // 2,000 draws with p = 0.9: 1,800 with a standard deviation of 13.
        Assert.InRange(scan.Plots.Count, 1_740, 1_860);
        Assert.Equal(2_000, scan.Tracks.Count);
        double slant = Math.Sqrt((30_000.0 * 30_000) + (5_070.0 * 5_070));
        double[] range = [.. scan.Plots.Select(p => p.SlantRangeMetres - slant)];
        double[] azimuth =
        [
            .. scan.Plots.Select(p => Math.IEEERemainder(p.AzimuthDegrees - ((p.TargetId!.Value - 1) * 0.18), 360)),
        ];
        Assert.Equal(0, range.Average(), 1.0);
        Assert.Equal(10, Math.Sqrt(range.Average(e => e * e)), 0.7);
        Assert.Equal(0.2, Math.Sqrt(azimuth.Average(e => e * e)), 0.015);
        Plot plot = scan.Plots[0];
        Assert.Equal(plot.SlantRangeMetres, Math.Sqrt(
            Math.Pow(Geodesy.Between(Below, plot.Position.Point).DistanceMetres, 2) + (5_070.0 * 5_070)), 30.0);
        Assert.Equal(0.2, plot.AzimuthErrorDegrees, 1e-12);
    }

    [Fact]
    public async Task TheSameRequestGivesTheSamePlotsAndAnotherMomentNewErrors()
    {
        Target[] targets = [.. Enumerable.Range(1, 50).Select(i => Target((ulong)i, i, 20_000, 30, i))];

        MtiScan first = await Run(Request(), null, targets);
        MtiScan again = await Run(Request(), null, [.. targets.AsEnumerable().Reverse()]);
        MtiScan later = await Run(Request() with { Time = Noon.AddSeconds(1) }, null, targets);
        MtiScan seeded = await Run(Request(seed: 1), null, targets);

        Assert.Equal(first.Plots, again.Plots);
        Assert.NotEqual(first.Plots, later.Plots);
        Assert.NotEqual(first.Plots, seeded.Plots);
        Assert.All(first.Plots, p => Assert.Null(p.TargetId));
        Assert.Contains(first.Info.Seeds, s => s.Purpose == "mti");
        Assert.Equal("mti/1", Assert.Single(first.Info.Profiles));
    }

    [Fact]
    public async Task OnlyWhatIsInTheSectorIsSeen()
    {
        Target[] targets =
        [
            Target(1, 350, 20_000, 30, 0), Target(2, 15, 20_000, 30, 0), Target(3, 25, 20_000, 30, 0),
            Target(4, 0, 60_000, 30, 0),
        ];

        MtiScan scan = await Run(Request(scan: Scan(maximum: 50_000, opening: 40)), Certain(), targets);

        Assert.Equal([1UL, 2UL], scan.Tracks.Select(t => t.Number));
    }

    [Fact]
    public async Task TheRegionIsMeasuredOnTheGroundAndCutsTheRange()
    {
        MtiScan scan = await Run(
            Request(radar: Radar(region: 10_000)), Certain(),
            Target(1, 0, 9_900, 30, 0), Target(2, 0, 10_100, 30, 0));

        Assert.Equal(1UL, Assert.Single(scan.Tracks).Number);
        Assert.Contains(scan.Info.Notices, n => n.Code == "range.clipped-to-region");
    }

    [Fact]
    public async Task ASmoothEarthHidesWhatIsBeyondBothHorizons()
    {
        // At 100 m and 4/3 of the Earth's radius the horizon is 41.2 km away, that of a vehicle 2 m high 5.8 km.
        MtiScan scan = await Run(
            Request(radar: Radar(height: 100)), Certain(),
            Target(1, 0, 40_000, 30, 0), Target(2, 0, 48_000, 30, 0), Target(3, 0, 48_000, 30, 0, height: 100),
            Target(4, 0, 43_000, 30, 0));

        Assert.Equal([1UL, 3UL, 4UL], scan.Tracks.Select(t => t.Number));
        Assert.Contains(scan.Info.Notices, n => n.Code == "mti.no-terrain");
    }

    // A radar at 100 m sees 41.2 km far, the top of a ship 20 m high 18.4 km: together 59.7 km.
    [Theory]
    [InlineData(55_000, true)]
    [InlineData(61_000, false)]
    public async Task AShipIsSeenUntilItsTopIsBelowTheHorizonWithAndWithoutTerrain(double distance, bool seen)
    {
        Target ship = Target(1, 0, distance, 30, 0) with { Size = new TargetSize(100, 15, 20) };
        PlatformState radar = Radar(height: 100);

        MtiScan without = await Run(Request(radar: radar), Certain(), ship);
        MtiScan with = await Scanned(new Terrain((_, _) => 0), radar, ship);

        Assert.Equal(seen ? 1 : 0, without.Tracks.Count);
        Assert.Equal(seen ? 1 : 0, with.Tracks.Count);
    }

    [Fact]
    public async Task FalseAlarmsLieInTheSectorAndHaveNoTrack()
    {
        MtiScan scan = await Run(
            Request(scan: Core.Scan.Create(new Sector(90, 30, 0, 180, 10_000, 50_000), 2)),
            new MtiOptions { FalseAlarmsPerScan = 200 });

        Assert.Equal(200, scan.Plots.Count);
        Assert.Empty(scan.Tracks);
        Assert.All(scan.Plots, p =>
        {
            Assert.InRange(p.SlantRangeMetres, 10_000, 50_000);
            Assert.InRange(p.AzimuthDegrees, 75, 105);
            Assert.True(Math.Abs(p.LineOfSightSpeedMetresPerSecond) >= 2);
        });
    }

    [Fact]
    public async Task ARequestNamesItsRadarOnceAndAnAircraftNeedsItsSource()
    {
        var radar = new MtiRadar(new Source([]), new Platforms());
        CancellationToken ct = TestContext.Current.CancellationToken;
        MtiRequest named = Request() with { Radar = null, PlatformId = "a", Time = Noon.AddHours(1) };

        Assert.Equal(Noon.AddHours(1), (await radar.ScanAsync(named, ct)).Info.Time);
        await Assert.ThrowsAsync<InvalidRequestException>(
            async () => await radar.ScanAsync(Request() with { PlatformId = "a" }, ct));
        await Assert.ThrowsAsync<InvalidRequestException>(
            async () => await radar.ScanAsync(Request() with { Radar = null }, ct));
        await Assert.ThrowsAsync<InvalidRequestException>(
            async () => await radar.ScanAsync(Request() with { Type = default }, ct));
        await Assert.ThrowsAsync<InvalidRequestException>(
            async () => await new MtiRadar(new Source([])).ScanAsync(named, ct));
        await Assert.ThrowsAsync<RequestTooLargeException>(
            async () => await radar.ScanAsync(Request(scan: Scan(maximum: 2_000_000)), ct));
        Assert.Throws<ArgumentException>(
            () => new MtiRadar(new Source([]), options: new MtiOptions { Air = new MtiProfile(2, 0, 0, 0) }));
    }

    [Fact]
    public async Task NumbersOfTargetsAreTextInJson()
    {
        MtiScan scan = await Run(Request(), Certain(), Target(ulong.MaxValue, 0, 20_000, 30, 0));

        string largest = string.Create(CultureInfo.InvariantCulture, $"\"{ulong.MaxValue}\"");
        Assert.Contains(largest, JsonSerializer.Serialize(scan.Tracks), StringComparison.Ordinal);
        Assert.Contains(largest, JsonSerializer.Serialize(scan.Plots), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(540, true)]
    [InlineData(556, false)]
    public async Task ARidgeHidesWhatLiesBehindIt(double ridge, bool seen)
    {
        // Radar at 1,000 m, the top of the target at 202 m, 60 km apart. Half way the straight line is at
        // 601 m; over an Earth of 4/3 x 6,371 km it is lower by 30 km x 30 km / (2 x 8,495 km) = 53 m: 548 m.
        var terrain = new Terrain((_, north) => Math.Abs(north - 30_000) < 500 ? ridge : 0);

        MtiScan scan = await Scanned(terrain, Radar(height: 1_000), Target(1, 0, 60_000, 30, 0, height: 200));

        Assert.Equal(seen ? 1 : 0, scan.Tracks.Count);
        Assert.Equal(seen ? 1 : 0, scan.Plots.Count);
    }

    // Ground that rises northwards by 20 m in each km: 800 m at 40 km.
    private static double Slope(double east, double north) => north * 0.02;

    private static Target Vehicle() => Target(1, 0, 40_000, 30, 180) with { StandsOnGround = true };

    // The climb reads the heights of the ground itself. They must be those on which this module puts the vehicle.
    [Fact]
    public void TheClimbIsTakenFromTheSameHeightsAsThePlaceOfTheVehicle()
    {
        var layout = new TerrainLayout(-300, -300, 10, 61, 61);
        var builder = new TerrainGridBuilder(layout, new VerticalDatum("test"));
        var random = new Random(5);
        for (int i = 0; i < layout.Columns * layout.Rows; i++)
        {
            builder.Set(i % layout.Columns, i / layout.Columns, random.NextSingle() * 3);
        }

        var frame = new LocalFrame(new GeoPosition(47, 9, 0, VerticalReference.MeanSeaLevel));
        var terrain = new TerrainResult(frame, builder.ToGround(), new TerrainOrigin("test", "1", null), CreditSet.None, []);
        var mask = new TerrainMask(terrain);
        for (int i = 0; i < 200; i++)
        {
            (double east, double north) = ((random.NextDouble() * 500) - 250, (random.NextDouble() * 500) - 250);
            double heading = random.NextDouble() * 2 * Math.PI;
            (double toEast, double toNorth) = (Math.Sin(heading), Math.Cos(heading));
            var target = new Target(1, TargetType.Ground, new TargetSize(4, 2, 1.5),
                [new TargetState(At(0), new Velocity(10 * toEast, 10 * toNorth, 0), default, 0)]) { StandsOnGround = true };

            double climb = GroundMotion.VelocityOn(terrain, target, target.States[0]).UpMetresPerSecond;

            Assert.Equal(10 * (Height(GroundMotion.ReachMetres) - Height(-GroundMotion.ReachMetres)) / 30, climb, 1e-4);

            double Height(double ahead) => mask.HeightAt(At(ahead));

            GeoPosition At(double ahead) => frame.ToGeographic(new LocalPoint(east + (ahead * toEast), north + (ahead * toNorth), 0));
        }
    }

    private static MtiOptions Exact() => Certain() with { Ground = new MtiProfile(1, 0, 0, 2) };

    [Fact]
    public async Task AVehicleStandsOnTheGroundOfTheTerrain()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Target unflagged = Target(1, 0, 40_000, 30, 180);
        var radar = new MtiRadar(new Source([Vehicle()]), terrain: new Terrain(Slope), options: Exact());
        var below = new MtiRadar(new Source([unflagged]), terrain: new Terrain(Slope), options: Exact());

        MtiScan scan = await radar.ScanAsync(Request(), ct);

        // At a height of 0 the same target is under the ground.
        Assert.Empty((await below.ScanAsync(Request(), ct)).Tracks);
        Assert.Equal(800, Assert.Single(scan.Tracks).Position.HeightMetres, 1.0);
        // Two points at 5,000 m and 800 m, 40 km apart on a sphere of 6,371 km:
        // range^2 = 4,200^2 + 40,000^2 x (1 + 5,000 / R) x (1 + 800 / R), so 40,238 m.
        Assert.Equal(40_238, Assert.Single(scan.Plots).SlantRangeMetres, 3.0);
        Assert.DoesNotContain(scan.Info.Notices, n => n.Code == "mti.ground-height-assumed");
    }

    // Ground that rises northwards by 8 percent, 800 m high at 40 km. The vehicle comes down towards the radar at 30 m/s and
    // 2.4 m/s. The radar is 4,074 m above the plane through the vehicle and 40,238 m away, so the descent takes
    // 2.4 * 4,074 / 40,238 = 0.243 m/s from the speed at which it approaches.
    [Fact]
    public async Task OnASlopeTheClimbIsPartOfTheSpeed()
    {
        static double Steep(double east, double north) => 800 + ((north - 40_000) * 0.08);
        var ground = new Terrain(Steep);
        var surface = new Terrain(Steep) { IsSurface = true };
        Target level = Vehicle() with { States = [Vehicle().States[0] with { RoadLeavesTerrain = true }] };

        MtiScan climbing = await Exactly(ground, Vehicle());
        MtiScan bridge = await Exactly(ground, level);
        MtiScan unknown = await Exactly(surface, Vehicle());
        MtiScan none = await Exactly(surface, level);

        double speed = Assert.Single(bridge.Plots).LineOfSightSpeedMetresPerSecond;
        Assert.Equal(-0.243, Assert.Single(climbing.Plots).LineOfSightSpeedMetresPerSecond - speed, 0.003);
        Assert.Equal(speed, Assert.Single(unknown.Plots).LineOfSightSpeedMetresPerSecond);
        Assert.Equal(-2.4, Assert.Single(climbing.Tracks).ClimbMetresPerSecond, 1e-2);
        Assert.Equal(0, Assert.Single(unknown.Tracks).ClimbMetresPerSecond);
        Assert.Contains(unknown.Info.Notices, n => n.Code == "mti.climb-unknown");
        Assert.All([climbing, bridge, none], scan => Assert.DoesNotContain(scan.Info.Notices, n => n.Code == "mti.climb-unknown"));

        static async Task<MtiScan> Exactly(Terrain terrain, Target vehicle) =>
            await new MtiRadar(new Source([vehicle]), terrain: terrain, options: Exact())
                .ScanAsync(Request(), TestContext.Current.CancellationToken);
    }

    // The sector begins exactly north of the radar. The slope of a vehicle there is read on both sides of it.
    [Fact]
    public async Task TheTerrainReachesFartherThanTheSector()
    {
        var terrain = new Terrain((_, _) => 0);

        await new MtiRadar(new Source([]), terrain: terrain).ScanAsync(
            Request(scan: Scan(maximum: 50_000, centre: 45, opening: 90)), TestContext.Current.CancellationToken);

        GeoBounds area = terrain.Asked!.LoadedArea;
        GeoPoint north = Geodesy.From(Below, 0, 20_000).Point;
        Assert.True(area.Contains(Geodesy.From(north, 270, GroundMotion.ReachMetres).Point));
        Assert.False(area.Contains(Geodesy.From(north, 270, 2 * GroundMotion.ReachMetres).Point));
        Assert.True(area.Contains(Geodesy.From(Below, 180, GroundMotion.ReachMetres).Point));

        // Nothing in the air or at sea takes its climb from the ground.
        MtiRequest other = Request(scan: Scan(maximum: 50_000, centre: 45, opening: 90));
        foreach (TargetType type in new[] { TargetType.Air, TargetType.Maritime })
        {
            await new MtiRadar(new Source([]), terrain: terrain).ScanAsync(
                new MtiRequest { Radar = other.Radar, Scan = other.Scan, Type = type }, TestContext.Current.CancellationToken);
            Assert.False(terrain.Asked!.LoadedArea.Contains(Geodesy.From(Below, 270, 1).Point));
        }
    }

    [Fact]
    public async Task ARidgeStillHidesAVehicle()
    {
        var ridge = new Terrain((east, north) => Math.Abs(north - 20_000) < 500 ? 3_500 : Slope(east, north));

        MtiScan scan = await Scanned(ridge, Radar(), Vehicle());

        Assert.Empty(scan.Tracks);
        Assert.Empty(scan.Plots);
    }

    [Fact]
    public async Task AVehicleWhereTheTerrainHasNoHeightStaysVisible()
    {
        var gap = new Terrain((east, north) => Math.Abs(north - 40_000) < 1_000 ? double.NaN : Slope(east, north));

        MtiScan scan = await Scanned(gap, Radar(), Vehicle());

        Assert.Equal(0, Assert.Single(scan.Tracks).Position.HeightMetres);
        Assert.Contains(scan.Info.Notices, n => n.Code == "mti.terrain-gaps");
    }

    [Fact]
    public async Task AVehicleOutsideTheSectorReportsNoGap()
    {
        // As a grid of a narrow sector towards north: nothing behind the radar.
        var terrain = new Terrain((east, north) => north < -1_000 ? double.NaN : Slope(east, north));
        Target behind = Target(2, 180, 40_000, 30, 180) with { StandsOnGround = true };
        var radar = new MtiRadar(new Source([Vehicle(), behind]), terrain: terrain, options: Exact());

        MtiScan scan = await radar.ScanAsync(
            Request(scan: Core.Scan.Create(new Sector(0, 40, 0, 180, 0, 55_000), 2)), TestContext.Current.CancellationToken);

        Assert.Single(scan.Tracks);
        Assert.DoesNotContain(scan.Info.Notices, n => n.Code == "mti.terrain-gaps");
    }

    [Fact]
    public async Task WithoutTerrainTheAssumedHeightIsNamed()
    {
        MtiScan vehicle = await Run(Request(), Certain(), Vehicle());
        MtiScan other = await Run(Request(), Certain(), Target(1, 0, 40_000, 30, 180));

        Assert.Equal(0, Assert.Single(vehicle.Tracks).Position.HeightMetres);
        Assert.Contains(vehicle.Info.Notices, n => n.Code == "mti.ground-height-assumed");
        Assert.DoesNotContain(other.Info.Notices, n => n.Code == "mti.ground-height-assumed");
    }

    [Fact]
    public async Task ATargetInsideAMountainIsHidden()
    {
        Target inside = Target(1, 0, 40_000, 100, 180, height: 2_000, type: TargetType.Air);
        Target above = Target(2, 90, 40_000, 100, 270, height: 2_000, type: TargetType.Air);
        var mountain = new Terrain((_, north) => north > 38_000 ? 3_000 : 0);

        MtiScan scan = await new MtiRadar(new Source([inside, above]), terrain: mountain, options: Certain())
            .ScanAsync(Request(TargetType.Air), TestContext.Current.CancellationToken);
        MtiScan without = await Run(Request(TargetType.Air), Certain(), inside, above);

        Assert.Equal(2UL, Assert.Single(scan.Tracks).Number);
        Assert.DoesNotContain(scan.Plots, p => p.TargetId == 1);
        Assert.Equal(2, without.Tracks.Count);
    }

    [Fact]
    public async Task TheProductNamesTheTerrainAndTheRequestDoesNotDependOnTheTargets()
    {
        var terrain = new Terrain((_, _) => 0);

        MtiScan empty = await Scanned(terrain, Radar());
        SceneRequest first = terrain.Asked!;
        MtiScan full = await Scanned(terrain, Radar(), Target(1, 0, 20_000, 30, 0));
        SceneRequest second = terrain.Asked!;

        Assert.Equal(first.LoadedArea, second.LoadedArea);
        Assert.Equal(90, second.SmallestDetailMetres);
        Assert.Equal(SurfaceModelPolicy.UseWithoutObjects, second.SurfacePolicy);
        Assert.True(second.LoadedArea.Contains(Geodesy.From(Below, 0, 100_000).Point));
        Assert.True(second.LoadedArea.Contains(Geodesy.From(Below, 180, 100_000).Point));
        Assert.Equal("test", full.Info.VerticalDatum);
        Assert.Contains(full.Info.Credits, c => c.SourceId == "hills");
        Assert.Contains(full.Info.Notices, n => n.Code == "mti.terrain");
        Assert.Contains(full.Info.Notices, n => n.Code == "hills.coarse");
        Assert.DoesNotContain(empty.Info.Notices, n => n.Code == "mti.no-terrain");
    }

    [Fact]
    public async Task ANarrowSectorLoadsItsOwnSideOnly()
    {
        var terrain = new Terrain((_, _) => 0);

        await new MtiRadar(new Source([]), terrain: terrain).ScanAsync(
            Request(scan: Scan(maximum: 50_000, centre: 90, opening: 40)), TestContext.Current.CancellationToken);

        GeoBounds area = terrain.Asked!.LoadedArea;
        Assert.True(area.Contains(Below));
        Assert.True(area.Contains(Geodesy.From(Below, 70, 50_000).Point));
        Assert.True(area.Contains(Geodesy.From(Below, 110, 50_000).Point));
        Assert.False(area.Contains(Geodesy.From(Below, 270, 10_000).Point));
    }

    private static async Task<MtiScan> Scanned(Terrain terrain, PlatformState radar, params Target[] targets) =>
        await new MtiRadar(new Source(targets), terrain: terrain, options: Certain())
            .ScanAsync(Request(radar: radar), TestContext.Current.CancellationToken);

    // Heights by a function of the place, on corners 500 m apart out to 70 km.
    private sealed class Terrain(Func<double, double, double> height) : ISceneSource
    {
        public SceneRequest? Asked { get; private set; }

        public bool IsSurface { get; init; }

        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct)
        {
            Asked = request;
            var builder = new TerrainGridBuilder(
                new TerrainLayout(-70_000, -70_000, 500, 281, 281), new VerticalDatum("test"));
            for (int row = 0; row < 281; row++)
            {
                for (int column = 0; column < 281; column++)
                {
                    // As Geo gives them: heights from the plane of the frame, not from sea level.
                    double east = (column * 500) - 70_000, north = (row * 500) - 70_000;
                    double sea = request.Frame.ToGeographic(new LocalPoint(east, north, 0)).HeightMetres;
                    builder.Set(column, row, (float)(height(east, north) - sea));
                }
            }

            return ValueTask.FromResult(new TerrainResult(
                request.Frame, IsSurface ? builder.ToSurface() : builder.ToGround(), new TerrainOrigin("hills", "1", null),
                new CreditSet([new DataCredit { SourceId = "hills", AttributionText = "made up", LicenceName = "none", LicenceUrl = new Uri("https://example.org/"), DatasetVersion = "1", Duties = default }]),
                [new Notice("hills.coarse", "made up")]));
        }

        public ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class Platforms : IPlatformSource
    {
        public PlatformState GetState(string platformId, DateTimeOffset time) => Radar() with { Time = time };
    }
}
