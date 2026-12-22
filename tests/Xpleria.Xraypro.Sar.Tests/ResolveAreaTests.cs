using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Tests;

/// <summary>From the inputs of a request to a place on the ground, with the terrain source that covers it.</summary>
public sealed class ResolveAreaTests
{
    private static readonly GeoPoint Middle = new(50, 9);
    private static readonly GeoPoint Below = Geodesy.From(Middle, 270, 10000).Point;
    private static readonly double Azimuth = Geodesy.Between(Below, Middle).StartAzimuthDegrees;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static PlatformState Radar(double? heading = null) => new(
        new GeoPosition(Below.LatitudeDegrees, Below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
        null, heading, DateTimeOffset.UnixEpoch);

    private static SarInputs At(GeoPoint point, double width = 200) => new() { CentrePoint = point, SwathWidthMetres = width };

    private static SarInputs At(double range, double azimuth, double width = 200) => new()
    {
        SlantRangeMetres = range, CentreDirectionDegrees = azimuth, DirectionReference = DirectionReference.TrueNorth,
        SwathWidthMetres = width,
    };

    /// <summary>
    /// Two sources of ground. The better one ends at a longitude; its ground is higher by a constant than the other's.
    /// Heights are above sea level and depend on the longitude.
    /// </summary>
    private sealed class Ground(Func<double, double> height, double endsEast = double.PositiveInfinity, double higher = 0) : ISceneSource
    {
        public List<SceneRequest> Terrains { get; } = [];

        public HeightExtent Extent { get; init; } = new(-100, 900, 1200);

        /// <summary>Whether the bounds are those of the area asked for, and not <see cref="Extent"/>.</summary>
        public bool Exact { get; init; }

        public List<SceneRequest> Asked { get; } = [];

        public ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct)
        {
            Asked.Add(request);
            if (!Exact)
            {
                return new(Extent);
            }

            // About every metre.
            (double west, double east) = (request.LoadedArea.WestDegrees, request.LoadedArea.EastDegrees);
            int steps = (int)((east - west) * 72000) + 1;
            double[] heights = [.. Enumerable.Range(0, steps + 1).Select(i => height(west + ((east - west) * i / steps)))];
            return new(new HeightExtent(heights.Min(), heights.Max(), heights.Max()));
        }

        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct)
        {
            Terrains.Add(request);
            double spacing = request.SmallestDetailMetres;
            GeoBounds area = request.LoadedArea;
            LocalPoint[] corners = [.. new[]
            {
                new GeoPoint(area.SouthDegrees, area.WestDegrees), new(area.SouthDegrees, area.EastDegrees),
                new(area.NorthDegrees, area.WestDegrees), new(area.NorthDegrees, area.EastDegrees),
            }.Select(point => request.Frame.ToLocal(
                new GeoPosition(point.LatitudeDegrees, point.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel)))];
            int west = (int)Math.Floor(corners.Min(c => c.EastMetres) / spacing);
            int south = (int)Math.Floor(corners.Min(c => c.NorthMetres) / spacing);
            var layout = new TerrainLayout(
                west * spacing, south * spacing, spacing,
                (int)Math.Ceiling(corners.Max(c => c.EastMetres) / spacing) - west + 1,
                (int)Math.Ceiling(corners.Max(c => c.NorthMetres) / spacing) - south + 1);
            bool better = true;
            var place = new GeoPosition[layout.Columns * layout.Rows];
            for (int i = 0; i < place.Length; i++)
            {
                place[i] = request.Frame.ToGeographic(new LocalPoint(
                    layout.WestMetres + (i % layout.Columns * spacing), layout.SouthMetres + (i / layout.Columns * spacing), 0));
                better &= place[i].LongitudeDegrees <= endsEast || !request.RequestedArea.Contains(place[i].Point);
            }

            if (request.RequiredTerrain is TerrainOrigin required)
            {
                better = required.SourceId == "better" && better
                    ? true : required.SourceId == "worse" ? false : throw new DataUnavailableException("better", "not there.", false);
            }

            var builder = new TerrainGridBuilder(layout, new VerticalDatum("test"));
            for (int i = 0; i < place.Length; i++)
            {
                // The frame's plane rises above the curved Earth.
                double up = height(place[i].LongitudeDegrees) + (better ? higher : 0) - place[i].HeightMetres;
                builder.Set(i % layout.Columns, i / layout.Columns, (float)up);
            }

            return new ValueTask<TerrainResult>(new TerrainResult(
                request.Frame, builder.ToGround(), new TerrainOrigin(better ? "better" : "worse", "1", null), CreditSet.None,
                better ? [] : [new Notice("terrain.fallback", "worse")]));
        }
    }

    [Fact]
    public async Task APointGetsTheHeightOfItsGround()
    {
        // 100 m at the point, rising by 1 m in 50 m to the east.
        double perDegree = 1 / (50.0 / Geodesy.Between(Middle, new GeoPoint(50, 9.01)).DistanceMetres * 0.01);
        var ground = new Ground(longitude => 100 + ((longitude - 9) * perDegree));
        SarArea area = (await new SarImager(ground).ResolveAsync(At(Middle), Radar(), Token)).Value;
        Assert.Equal(100, area.Series.Geometry.ReferenceHeightMetres, 0.01);
        Assert.Equal(Middle, area.Series.Geometry.Anchor);
        Assert.Equal("better", area.Series.Scene.Terrain!.SourceId);
        Assert.Equal(new DataVersion("better", "1"), Assert.Single(area.Series.Scene.DataVersions));

        GeoPoint east = Geodesy.From(Middle, 90, 500).Point;
        SarArea higher = (await new SarImager(ground).ResolveAsync(At(east), Radar(), Token)).Value;
        Assert.Equal(110, higher.Series.Geometry.ReferenceHeightMetres, 0.05);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(250)]
    [InlineData(800)]
    public async Task ASlantRangeLeadsToTheGroundThatHasIt(double height)
    {
        // The range of the middle at this height, by the law of cosines at the Earth's centre.
        double radius = Geodesy.RadiusOfCurvatureMetres(Below, Azimuth);
        double range = Math.Sqrt(
            Math.Pow(3000 - height, 2) + (4 * (radius + 3000) * (radius + height) * Math.Pow(Math.Sin(10000 / (2 * radius)), 2)));
        Resolved<SarArea> resolved = await new SarImager(new Ground(_ => height)).ResolveAsync(At(range, Azimuth), Radar(), Token);
        Assert.InRange(Geodesy.Between(Middle, resolved.Value.Centre).DistanceMetres, 0, 0.1);
        Assert.Equal(height, resolved.Value.Series.Geometry.ReferenceHeightMetres, 0.01);
        Assert.InRange(resolved.Value.SlantRangeDifferenceMetres!.Value, -0.02, 0.02);
        Assert.Empty(resolved.Notices);
    }

    [Fact]
    public async Task OfSeveralPlacesAtOneRangeTheNearestCounts()
    {
        // Level ground, and in front of the place a valley 400 m deep from 9,880 to 9,920 m. Its near slope passes the
        // same range at 9,896 m and its far slope at 9,905 m.
        double perDegree = 10000 / (Middle.LongitudeDegrees - Below.LongitudeDegrees);
        var valley = new Ground(longitude =>
            -400 * Math.Max(0, 1 - (Math.Abs(((longitude - Below.LongitudeDegrees) * perDegree) - 9900) / 20))) { Exact = true };
        double radius = Geodesy.RadiusOfCurvatureMetres(Below, Azimuth);
        double range = Math.Sqrt((3000.0 * 3000) + (4 * (radius + 3000) * radius * Math.Pow(Math.Sin(10000 / (2 * radius)), 2)));
        Resolved<SarArea> resolved = await new SarImager(valley).ResolveAsync(At(range, Azimuth), Radar(), Token);
        Assert.InRange(Geodesy.Between(Below, resolved.Value.Centre).DistanceMetres, 9894, 9898);
        Notice notice = Assert.Single(resolved.Notices);
        Assert.Equal("sar.range-ambiguous", notice.Code);
        Assert.StartsWith("3 places", notice.Text, StringComparison.Ordinal);

        // A coarser question could be answered with averages, which hide a peak or a valley.
        Assert.All(valley.Asked, request => Assert.Equal(1, request.SmallestDetailMetres));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACoarseSearchIsReported(bool exact)
    {
        // From 20 km up, bounds from -3,000 to 19,500 m leave a stretch from 6.9 to 24.0 km, read in 1,000 steps.
        PlatformState high = Radar() with
        {
            Position = new GeoPosition(Below.LatitudeDegrees, Below.LongitudeDegrees, 20000, VerticalReference.MeanSeaLevel),
        };
        var ground = new Ground(_ => 0) { Extent = new(-3000, 19500, 19500), Exact = exact };
        Resolved<SarArea> resolved = await new SarImager(ground).ResolveAsync(At(24000, Azimuth), high, Token);
        Assert.Equal(0, resolved.Value.Series.Geometry.ReferenceHeightMetres, 0.01);
        Assert.Equal(exact ? [] : ["sar.range-coarse"], resolved.Notices.Select(notice => notice.Code));
        Assert.All(resolved.Notices, notice => Assert.Contains("17 m", notice.Text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADirectionFromTheNoseFindsTheSameGround()
    {
        // The ground rises to the east, so another direction would meet it at another height.
        var imager = new SarImager(new Ground(longitude => 300 + ((longitude - 9) * 2000)));
        SarArea fromNorth = (await imager.ResolveAsync(At(10400, Azimuth), Radar(), Token)).Value;
        SarInputs inputs = At(10400, Azimuth - 45) with { DirectionReference = DirectionReference.AircraftNose };
        SarArea fromNose = (await imager.ResolveAsync(inputs, Radar(45), Token)).Value;
        Assert.InRange(Geodesy.Between(fromNorth.Centre, fromNose.Centre).DistanceMetres, 0, 0.01);
        Assert.Equal(fromNorth.Series.Geometry.ReferenceHeightMetres, fromNose.Series.Geometry.ReferenceHeightMetres, 0.001);
        Assert.InRange(fromNorth.SlantRangeDifferenceMetres!.Value, -0.02, 0.02);
    }

    [Fact]
    public async Task OnlyTheGroundIsSearchedNotTheTopOfAMast()
    {
        var low = new Ground(_ => 0) { Extent = new(0, 0, 2900) };
        await new SarImager(low).ResolveAsync(At(10440, Azimuth), Radar(), Token);
        GeoBounds searched = low.Terrains[0].LoadedArea;
        Assert.InRange((searched.EastDegrees - searched.WestDegrees) * 71000, 10, 200);
    }

    [Fact]
    public async Task TheSourceIsTheOneThatCoversTheWholeArea()
    {
        // The better source holds the point but ends 50 m east of it. Its ground is 7 m higher.
        double end = Geodesy.From(Middle, 90, 50).Point.LongitudeDegrees;
        var ground = new Ground(_ => 100, end, 7);
        var imager = new SarImager(ground);
        Resolved<SarArea> wide = await imager.ResolveAsync(At(Middle), Radar(), Token);
        Assert.Equal("worse", wide.Value.Series.Scene.Terrain!.SourceId);
        Assert.Equal(100, wide.Value.Series.Geometry.ReferenceHeightMetres, 0.01);
        Assert.Equal("terrain.fallback", Assert.Single(wide.Notices).Code);

        Resolved<SarArea> narrow = await imager.ResolveAsync(At(Middle, 60), Radar(), Token);
        Assert.Equal("better", narrow.Value.Series.Scene.Terrain!.SourceId);
        Assert.Equal(107, narrow.Value.Series.Geometry.ReferenceHeightMetres, 0.01);

        // The next area of the series lies where its source has nothing. It is refused, not taken from the other.
        GeoPoint beside = Geodesy.From(Middle, 90, 100).Point;
        await Assert.ThrowsAsync<DataUnavailableException>(
            () => imager.ResolveAsync(At(beside, 60), narrow.Value.Series, Token));

        // To the west it fits.
        GeoPoint west = Geodesy.From(Middle, 270, 100).Point;
        Resolved<SarArea> next = await imager.ResolveAsync(At(west, 60), narrow.Value.Series, Token);
        Assert.Same(narrow.Value.Series, next.Value.Series);
        Assert.Equal("sar.series", Assert.Single(next.Notices).Code);
        Assert.DoesNotContain(narrow.Notices, notice => notice.Code == "sar.series");
    }

    [Fact]
    public async Task WrongInputsAreRefusedBeforeAnyDataIsRead()
    {
        var ground = new Ground(_ => 0);
        var imager = new SarImager(ground);
        await Refused("SwathWidthMetres", new SarInputs { CentrePoint = Middle });
        await Refused("CentreDirectionDegrees", new SarInputs { SlantRangeMetres = 10440, SwathWidthMetres = 200 });
        await Refused("SlantRangeMetres", new SarInputs { SwathWidthMetres = 200 });
        await Refused("DirectionReference", At(10440, 90) with { DirectionReference = DirectionReference.AircraftNose });
        Assert.Empty(ground.Terrains);

        async Task Refused(string field, SarInputs inputs) => Assert.Equal(
            field, (await Assert.ThrowsAsync<InvalidRequestException>(() => imager.ResolveAsync(inputs, Radar(), Token))).Field);
    }

    [Fact]
    public async Task AnAircraftIsAskedForItsStateAtTheTimeOfTheRequest()
    {
        var ground = new Ground(_ => 0);
        var fleet = new Fleet();
        var clock = new Clock();
        var imager = new SarImager(ground, fleet, new SarOptions { Clock = clock });
        SarArea now = (await imager.ResolveAsync(At(Middle), "radar-1", ct: Token)).Value;
        Assert.Equal(clock.GetUtcNow(), now.Series.Geometry.Radar.Time);
        DateTimeOffset later = clock.GetUtcNow().AddHours(1);
        SarArea then = (await imager.ResolveAsync(At(Middle), "radar-1", later, Token)).Value;
        Assert.Equal(later, then.Series.Geometry.Radar.Time);
        Assert.Equal("radar-1", then.Series.Geometry.Radar.PlatformId);
        await Assert.ThrowsAsync<InvalidRequestException>(() => new SarImager(ground).ResolveAsync(At(Middle), "radar-1", ct: Token));
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class Fleet : IPlatformSource
    {
        public PlatformState GetState(string platformId, DateTimeOffset time) => Radar() with { PlatformId = platformId, Time = time };
    }
}
