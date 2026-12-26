using System.Collections.Concurrent;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Moving;
using Xpleria.Xraypro.Sar.Tests.Imaging;
using static Xpleria.Xraypro.Sar.Tests.Moving.MovingVehicleTests;

namespace Xpleria.Xraypro.Sar.Tests.Moving;

/// <summary>Moving vehicles that are not in the scene of the image, but whose echo is in the image.</summary>
public sealed class OutsideVehicleTests
{
    private const string LeftOut = "sar.vehicles-left-out";

    private static readonly GeoPoint Centre = new(50, 9);
    private static readonly TargetSize Car = new(4, 2, 1.5);
    private static readonly SarOptions OnlyVehicles = SarImagerTests.Plain with { Brightness = new OnlyMetal() };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The first two are the table of the design page. The third is calculated by its rule: the vehicle is 10,500 m away and
    // recedes at 36 m/s, so its echo lies 10,500 * 0.36 = 3,780 m back, at the distance sqrt(10,500^2 - 3,780^2) = 9,796 m.
    [Theory]
    [InlineData(0, 10, -1000, -50.13)]
    [InlineData(0, -10, 1000, -50.13)]
    [InlineData(500, 36, -3780, -704)]
    public async Task TheEchoOfAVehicleOutsideTheSceneAppearsWhereItIsCalculated(
        double atEast, double east, double shift, double nearer)
    {
        var land = new Land();
        SarRequest request = Request(atEast + nearer, shift, 100);

        SarImage image = await Imager(land, Vehicle(1, new TargetSize(1, 1, 0.2), atEast, 0, east, 0))
            .RenderAsync(request, Token);
        SarImage without = await Imager(land).RenderAsync(request, Token);

        List<LocalPoint> places = Changed(without, image);
        Assert.Empty(image.Info.Notices);
        Assert.Equal(shift, (places.Min(p => p.NorthMetres) + places.Max(p => p.NorthMetres)) / 2, 1.5);
        Assert.Equal(atEast + nearer, (places.Min(p => p.EastMetres) + places.Max(p => p.EastMetres)) / 2, 1.5);
        Assert.False(land.Given.First().Contains(At(atEast, 0)));
        Assert.Contains(land.Given, area => area.Contains(At(atEast, 0)));
    }

    [Fact]
    public async Task TheEchoIsTheSameInAnImageThatContainsTheVehicle()
    {
        Target vehicle = Vehicle(1, Car, 0, 0, -10, 0);
        var apart = new Land();
        var together = new Land();

        SarImage small = await Imager(apart, vehicle).RenderAsync(Request(-50, 1000, 100), Token);
        SarImage large = await Imager(together, vehicle).RenderAsync(Request(-25, 500, 200, 1300), Token);

        Assert.Equal(2, apart.Given.Count);
        Assert.Single(together.Given);
        Assert.True(Sum(small) > 0);
        Assert.InRange(Sum(small) / Sum(large), 0.999, 1.001);
    }

    // The radar stands 3,000 m high and 10,000 m to the west, so the shadow of the wall is 100 m long.
    [Theory]
    [InlineData(-90, false)]
    [InlineData(-120, true)]
    public async Task ABuildingHidesAVehicleOutsideTheScene(double wallEnds, bool visible)
    {
        var land = new Land(LineTracerTests.Box((float)wallEnds - 5, (float)wallEnds, -40, 40, 30));

        SarImage image = await Imager(land, Vehicle(1, Car, 0, 0, -10, 0)).RenderAsync(Request(-50, 1000, 100), Token);

        Assert.Equal(visible, Sum(image) > 0);
        Assert.Empty(image.Info.Notices);
    }

    // The lorry stands across the line of sight. If it moves at all, it is no part of the scene.
    [Theory]
    [InlineData(0, false)]
    [InlineData(0.01, true)]
    public async Task OnlyAWaitingVehicleHidesOneOutsideTheScene(double speed, bool visible)
    {
        Target lorry = Vehicle(2, new TargetSize(16.5, 2.5, 5), -8, 0, 0, speed);

        SarImage image = await Imager(new Land(), Vehicle(1, Car, 0, 0, -10, 0), lorry)
            .RenderAsync(Request(-50, 1000, 100), Token);

        Assert.Equal(visible, Sum(image) > 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutDataAroundItAVehicleIsLeftOutAndTheImageStays(bool heights)
    {
        GeoPoint place = At(0, 0);
        var land = new Land { NoHeights = heights ? place : null, NoScene = place };
        SarRequest request = Request(-50, 1000, 100);

        SarImage image = await Imager(land, Vehicle(1, Car, 0, 0, -10, 0)).RenderAsync(request, Token);

        Assert.Equal([LeftOut], Codes(image));
        Assert.StartsWith("1 moving", image.Info.Notices[0].Text, StringComparison.Ordinal);
        AssertSamePicture(await Imager(land).RenderAsync(request, Token), image);
    }

    [Fact]
    public async Task FiftyVehiclesFromOutsideAreDrawnAndTheLastOnesLeftOut()
    {
        // The source gives them in the wrong order.
        Target[] vehicles = [.. Enumerable.Range(0, 52)
            .Select(i => Vehicle((ulong)i, new TargetSize(1, 1, 1), 0, i - 26, -10, 0)).Reverse()];
        SarRequest request = Request(-50, 1000, 100);

        SarImage tooMany = await Imager(new Land(), vehicles).RenderAsync(request, Token);
        SarImage fifty = await Imager(new Land(), vehicles[2..]).RenderAsync(request, Token);

        Assert.Equal([LeftOut], Codes(tooMany));
        Assert.StartsWith("2 moving", tooMany.Info.Notices[0].Text, StringComparison.Ordinal);
        Assert.Contains("more than 50 outside", tooMany.Info.Notices[0].Text, StringComparison.Ordinal);
        Assert.Empty(fifty.Info.Notices);
        AssertSamePicture(fifty, tooMany);
    }

    [Fact]
    public async Task AVehicleWhoseEchoFallsBesideTheImageNeedsNoScene()
    {
        var land = new Land();

        SarImage image = await Imager(land, Vehicle(1, Car, 0, 0, -10, 0), Vehicle(2, Car, 0, 500, 3, 0))
            .RenderAsync(Request(-50, 1200, 100), Token);

        Assert.Single(land.Given);
        Assert.Empty(image.Info.Notices);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IfTheSourceHasNoVehiclesAroundTheSceneThoseInItAreDrawn(bool tooLarge)
    {
        Exception reason = tooLarge
            ? new RequestTooLargeException("the area is too large.")
            : new DataUnavailableException("roads", "it took too long.", true);
        Target inside = Vehicle(1, Car, 0, 0, 0, 5);
        SarRequest request = Request(0, 0, 100);

        SarImage image = await new SarImager(new Land(), options: OnlyVehicles, targets: new OnlyOnce(inside, reason))
            .RenderAsync(request, Token);
        SarImage whole = await Imager(new Land(), inside).RenderAsync(request, Token);

        Assert.Equal(["sar.outside-vehicles-missing"], Codes(image));
        Assert.True(Sum(image) > 0);
        AssertSamePicture(whole, image);
    }

    // Without the vehicles of its own scene an image would be wrong, so there the reason is passed on.
    [Fact]
    public async Task IfTheSourceCannotServeTheSceneTheImageFails()
    {
        var source = new OnlyOnce(Vehicle(1, Car, 0, 0, 0, 5), new RequestTooLargeException("the area is too large."), answers: 0);

        await Assert.ThrowsAsync<RequestTooLargeException>(() =>
            new SarImager(new Land(), options: OnlyVehicles, targets: source).RenderAsync(Request(0, 0, 100), Token));
    }

    [Fact]
    public async Task TheImageNamesWhatTheSmallScenesComeFrom()
    {
        SarRequest request = Request(-50, 1000, 100);
        var land = new Land { NamedAt = At(0, 0) };

        SarImage image = await Imager(land, Vehicle(1, Car, 0, 0, -10, 0)).RenderAsync(request, Token);
        SarImage without = await Imager(land).RenderAsync(request, Token);

        Assert.Equal(["far"], image.Info.Credits.Select(credit => credit.SourceId));
        Assert.Empty(without.Info.Credits);
    }

    // Hills and towers, and vehicles all around whose echoes lie in the image.
    [Fact]
    public async Task TheNumberOfCoresChangesNoBit()
    {
        Target[] vehicles = [.. Enumerable.Range(0, 12).Select(i =>
        {
            double speed = ((i % 4) - 1.5) * 6;
            return Vehicle((ulong)i, new TargetSize(12, 2.5, 4), (i * 5) - 30, speed * 30, speed, 2);
        })];
        SarRequest request = Near(100);

        SarImage one = await With(1, vehicles).RenderAsync(request, Token);
        SarImage more = await With(6, vehicles).RenderAsync(request, Token);
        SarImage without = await With(6).RenderAsync(request, Token);

        AssertSamePicture(one, more);
        Assert.Equal(one.Info.Notices, more.Info.Notices);
        Assert.NotEmpty(Changed(without, one));

        static SarImager With(int cores, params Target[] vehicles) => new(
            new SarImagerTests.Country(), options: new SarOptions { MaxDegreeOfParallelism = cores }, targets: new Vehicles(vehicles));
    }

    // Calculated on the design page for a far edge 10,000 m away, without the smear of 2 * 36 m/s * 2 s = 144 m.
    [Theory]
    [InlineData(100, 719, 3859)]
    [InlineData(20, 1676, 6028)]
    public void TheSearchAreaIsAsCalculated(double speed, double behind, double beside)
    {
        ImagePlacement placement = ImagePlacement.Create(Request(-500, 0, 1000, flight: speed).Area, 1, RangeProjection.Ground);

        GeoBounds search = placement.Search(0, 0, 0, 0, 36, speed, 2, 0.5);

        LocalPoint corner = Local(new GeoPoint(search.NorthDegrees, search.EastDegrees));
        LocalPoint other = Local(new GeoPoint(search.SouthDegrees, search.WestDegrees));
        Assert.Equal(behind, corner.EastMetres, 5.0);
        Assert.Equal(500 + beside + 144, corner.NorthMetres, 5.0);
        Assert.Equal(-500 - beside - 144, other.NorthMetres, 5.0);
        Assert.Equal(-1000, other.EastMetres, 5.0);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(100)]
    public async Task EveryVehicleWhoseEchoIsInTheImageIsInTheSearchArea(double flight)
    {
        SarArea area = Request(0, 0, 1000, flight: flight).Area;
        ImagePlacement placement = ImagePlacement.Create(area, 1, RangeProjection.Ground);
        Exposure exposure = Exposure.Of(2);
        Scene scene = await new Land().GetSceneAsync(
            SceneLoader.Request(area.Series, 1, SceneFootprint.FromQuad(placement.Outline(0)), null), Token);
        MovingVehicles expected = MovingVehicles.Choose(
            scene, SceneMesh.Create(scene, 1, Token), placement.ToFrame(0, 1.5, ct: Token), area.Series.Geometry, exposure, [], 0, 0, Token);
        GeoBounds search = placement.Search(0, 1.5, 0, 3, 36, flight, 2, MovingVehicles.GreatestDisplacement);
        var random = new Random(3);
        int inImage = 0;
        for (int i = 0; i < 100_000; i++)
        {
            double heading = random.NextDouble() * 2 * Math.PI;
            double speed = Math.Sqrt(random.NextDouble()) * 36;
            Target vehicle = Vehicle(
                1, new TargetSize(1, 1, 1.5), (random.NextDouble() * 6000) - 2000, (random.NextDouble() * 20_000) - 10_000,
                speed * Math.Sin(heading), speed * Math.Cos(heading));
            vehicle = vehicle with { States = [.. Enumerable.Range(0, exposure.Moments).Select(m => Vehicles.Moved(
                vehicle.States[0], DateTimeOffset.UnixEpoch + TimeSpan.FromSeconds(exposure.Offset(m))))] };
            (bool canAppear, bool isBeyondBeam) = expected.Expect(vehicle, 0, 0);
            if (canAppear && !isBeyondBeam)
            {
                inImage++;
                Assert.Contains(vehicle.States, state => search.Contains(state.Position.Point));
            }
        }

        Assert.True(inImage > 200);
    }

    private static LocalPoint Local(GeoPoint point) => new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel))
        .ToLocal(new GeoPosition(point.LatitudeDegrees, point.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));

    // An image around a place given from the middle of the series, which is 10,000 m from the radar. A short exposure keeps
    // the vehicles close to where they are at its middle.
    internal static SarRequest Request(double east, double north, double width, double? length = null, double flight = 100)
    {
        SarSeries series = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = Centre, SwathWidthMetres = 60 },
            SarImagerTests.Radar(10_000, 3000, new Velocity(0, flight, 0)), 0).Value.Series;
        return new SarRequest
        {
            Area = RequestConvention.Default.ToSarArea(
                new SarInputs { CentrePoint = At(east, north), SwathWidthMetres = width, AlongTrackLengthMetres = length ?? width },
                series).Value,
            PixelSpacingMetres = 1, ResolutionMetres = 0, ExposureSeconds = 0.2,
        };
    }

    private static SarRequest Near(double width) => new()
    {
        Area = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = Centre, SwathWidthMetres = width },
            SarImagerTests.Radar(3000, 3000, new Velocity(0, 100, 0)), 0).Value,
        PixelSpacingMetres = 0.5,
    };

    private static SarImager Imager(Land land, params Target[] vehicles) =>
        new(land, options: OnlyVehicles, targets: new Vehicles(vehicles));

    /// <summary>Level ground with some buildings, of which every request gets only the part it asks for.</summary>
    private sealed class Land(params Solid[] solids) : ISceneSource
    {
        /// <summary>The areas of the scenes given, that of the image first.</summary>
        public ConcurrentQueue<GeoBounds> Given { get; } = new();

        public GeoPoint? NoHeights { get; init; }

        public GeoPoint? NoScene { get; init; }

        /// <summary>A scene that holds this place names a source.</summary>
        public GeoPoint? NamedAt { get; init; }

        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct) => throw new NotSupportedException();

        // The bounds for the image itself reach to the point below the radar and are always known.
        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct) =>
            NoHeights is GeoPoint place && request.LoadedArea.Contains(place)
                ? throw new DataUnavailableException("land", "nothing here.", false)
                : new(new HeightExtent(0, 0, solids.Select(solid => 60.0).Append(0).Max()));

        public ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
        {
            GeoBounds area = request.LoadedArea;
            if (NoScene is GeoPoint place && area.Contains(place))
            {
                throw new DataUnavailableException("land", "nothing here.", false);
            }

            Given.Enqueue(area);
            LocalPoint low = Local(new GeoPoint(area.SouthDegrees, area.WestDegrees));
            LocalPoint high = Local(new GeoPoint(area.NorthDegrees, area.EastDegrees));
            const double Spacing = 10;
            var layout = new TerrainLayout(
                low.EastMetres - 5, low.NorthMetres - 5, Spacing,
                (int)((high.EastMetres - low.EastMetres) / Spacing) + 3, (int)((high.NorthMetres - low.NorthMetres) / Spacing) + 3);
            var parts = new SceneParts
            {
                Frame = request.Frame, Terrain = GroundGrid.Create(layout, new float[layout.Columns * layout.Rows], new VerticalDatum("test")),
                Credits = NamedAt is GeoPoint named && area.Contains(named)
                    ? new CreditSet([new DataCredit
                    {
                        SourceId = "far", AttributionText = "Far", LicenceName = "Test licence", DatasetVersion = "1",
                        LicenceUrl = new Uri("https://example.org/licence"), Duties = LicenceDuties.Attribution,
                    }])
                    : CreditSet.None,
            };
            foreach (Solid solid in solids)
            {
                // All of them stand at the middle of the series.
                if (area.Contains(At(-90, 0)) || area.Contains(At(-122, 0)))
                {
                    parts.Solids.Add(solid);
                }
            }

            return new(Scene.Create(parts));
        }
    }

    /// <summary>Answers the first question and fails at the next one.</summary>
    private sealed class OnlyOnce(Target target, Exception reason, int answers = 1) : ITargetSource
    {
        private readonly Vehicles _inner = new(target);

        public IReadOnlyList<SeedUse> Seeds => [];

        public ValueTask<SourceResult<Target>> GetTargetsAsync(TargetQuery query, CancellationToken ct) => _inner.Asked.Count < answers
            ? _inner.GetTargetsAsync(query, ct)
            : throw reason;
    }
}
