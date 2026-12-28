using System.Collections.Concurrent;
using System.Numerics;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Appearance;
using Xpleria.Xraypro.Sar.Tests.Imaging;
using Xpleria.Xraypro.Sar.Tests.Tracing;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Moving;

/// <summary>Moving vehicles in whole images.</summary>
public sealed class MovingVehicleTests
{
    private const string LeftOut = "sar.vehicles-left-out";
    private const string ShadowsLeftOut = "sar.shadows-left-out";

    private static readonly GeoPoint Centre = new(50, 9);
    private static readonly LocalFrame Frame = new(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The table of the design page: radar 3,000 m high and 10,000 m to the west, 100 m/s, 2 s. The aircraft flies north,
    // or south in the rows with -100. The places are measured in the finished image, one pixel is 1 m.
    [Theory]
    [InlineData(100, null, 10, 0, 0, -1000, -50.13, 2.00, 0.20)]
    [InlineData(100, null, -10, 0, 0, 1000, -50.13, 2.00, 0.20)]
    [InlineData(100, null, 0, 10, 0, 0, 0, 38.00, 0.08)]
    [InlineData(100, null, 0, -10, 0, 0, 0, 42.00, 0.13)]
    [InlineData(100, null, 10, 0, 1, -1000, -50.13, 198, 19.9)]
    [InlineData(-100, null, 10, 0, 0, 1000, -50.13, 2.00, 0.20)]
    [InlineData(-100, null, 0, -10, 0, 0, 0, 38.00, 0.08)]
    [InlineData(100, 30.0, -10, 0, 0, 1000, -50.13, 2.00, 0.20)]
    public async Task AVehicleAppearsWhereItIsCalculated(
        double flight, double? orientation, double east, double north, double braking,
        double shift, double nearer, double smear, double smearAcross)
    {
        // Only the part of the path where the echo is expected, and the true place, which V1 needs in the scene.
        // The series starts at the vehicle, because the scene has its origin there.
        bool turned = orientation is not null;
        SarSeries series = Request(60, radar: SarImagerTests.Radar(10_000, 3000, new Velocity(0, flight, 0))).Area.Series;
        var request = new SarRequest
        {
            Area = RequestConvention.Default.ToSarArea(
                new SarInputs
                {
                    CentrePoint = At(-25, shift / 2), SwathWidthMetres = turned ? 1300 : 200,
                    AlongTrackLengthMetres = Math.Abs(shift) + 300, OrientationDegrees = orientation,
                },
                series).Value,
            PixelSpacingMetres = 1, ResolutionMetres = 0, ExposureSeconds = 2,
        };
        Target vehicle = Vehicle(1, new TargetSize(1, 1, 0.2), 0, 0, east, north, braking);

        // Only metal returns anything, so the shadow does not count.
        SarOptions options = SarImagerTests.Plain with { Brightness = new OnlyMetal() };
        SarImage without = await new SarImager(Level(), options: options).RenderAsync(request, Token);
        SarImage with = await new SarImager(Level(), options: options, targets: new Vehicles(vehicle))
            .RenderAsync(request, Token);

        List<LocalPoint> places = Changed(without, with);
        Assert.Equal(2, with.ExposureSeconds);
        Assert.Empty(with.Info.Notices);

        // One pixel at each end, and in a turned image one more, because it is made from another one. The rest is rounding
        // of the coordinates.
        double pixel = (turned ? 2 : 1) + 1e-3;
        (double south, double top) = (places.Min(p => p.NorthMetres), places.Max(p => p.NorthMetres));
        (double west, double right) = (places.Min(p => p.EastMetres), places.Max(p => p.EastMetres));
        Assert.Equal(shift, (south + top) / 2, pixel);
        Assert.Equal(nearer, (west + right) / 2, pixel);
        Assert.Equal(smear, top - south, 2 * pixel);
        Assert.Equal(smearAcross, right - west, 2 * pixel);
    }

    // Double reflections are off, because a moving vehicle has none yet. Only metal returns anything, so the ground that
    // the parked one hides does not count.
    [Theory]
    [InlineData(0, 1, 0, 0)]
    [InlineData(0.5, 0, 0, 0)]
    [InlineData(0, 1, 0.2, 0)]
    [InlineData(0, 1, -0.2, 0)]
    [InlineData(0, 1, 0, 0.2)]
    [InlineData(0.5, 0, -0.2, 0.1)]
    public async Task AMovingVehicleIsAsBrightAsAParkedOne(double east, double north, double risesEast, double risesNorth)
    {
        SarOptions options = SarImagerTests.Plain with { MaxReflectionMetres = 0, Brightness = new OnlyMetal() };

        // Whole numbers of image lines, 0.25 m apart. Otherwise the parked one is hit by a line too many or too few.
        var size = new TargetSize(16.5, 2.5, 4);
        FixedSceneSource slope = SarImagerTests.Fixed((e, n) => (risesEast * e) + (risesNorth * n), []);

        Target vehicle = Vehicle(1, size, 0, 0, east, north);

        double moving = Sum(await Render(vehicle));
        double parked = Sum(await Render(
            vehicle with { States = [vehicle.States[0] with { Velocity = new Velocity(0, 0, 0) }] }));

        Assert.True(parked > 0);
        Assert.InRange(moving / parked, 0.98, 1.02);

        Task<SarImage> Render(Target vehicle) =>
            new SarImager(slope, options: options, targets: new Vehicles(vehicle)).RenderAsync(Request(100), Token);
    }

    // In slant range a pixel covers more ground the steeper the radar looks: here 1.41 and 3.2 times its length, and with
    // pixels of 3 m neighbouring columns differ by up to 9 percent. Each column is compared on its own. The echo of a moving
    // vehicle is widened by the strip of one ray, which shows in the first and last column of a face.
    [Theory]
    [InlineData(3000, 3000, 0.5, 0.05)]
    [InlineData(300, 900, 3, 0.01)]
    public async Task InSlantRangeEachColumnIsAsBrightAsThatOfAParkedVehicle(
        double distance, double height, double spacing, double within)
    {
        SarOptions options = SarImagerTests.Plain with { MaxReflectionMetres = 0, Brightness = new OnlyMetal() };
        Target vehicle = Vehicle(1, new TargetSize(16.5, 12, 4), 0, 0, 0.01, 0);

        double[] moving = await Columns(vehicle);
        double[] parked = await Columns(vehicle with { States = [vehicle.States[0] with { Velocity = new Velocity(0, 0, 0) }] });

        Assert.True(parked.Sum() > 0);
        Assert.InRange(moving.Sum() / parked.Sum(), 0.98, 1.02);
        for (int column = 0; column < parked.Length; column++)
        {
            Assert.InRange(moving[column] - parked[column], -within * parked.Max(), within * parked.Max());
        }

        async Task<double[]> Columns(Target vehicle)
        {
            SarRequest request = Request(100, radar: SarImagerTests.Radar(distance, height, new Velocity(0, 100, 0))) with
            {
                PixelSpacingMetres = spacing, Projection = RangeProjection.Slant, ResolutionMetres = 0, ExposureSeconds = 1,
            };
            SarImage image = await new SarImager(Level(), options: options, targets: new Vehicles(vehicle)).RenderAsync(request, Token);
            var sums = new double[image.Grid.Columns];
            for (int i = 0; i < image.Intensity.Length; i++)
            {
                sums[i % sums.Length] += image.Intensity.Span[i];
            }

            return sums;
        }
    }

    // The deck lies across all lines, 4,000 m up, and each ray that misses it is traced in nine layers of 500 m.
    [Fact]
    public async Task AHighDeckAndVehiclesDoNotUseUpTheUsualRays()
    {
        Solid box = LineTracerTests.Box(0, 10, -500, 500, 4000);
        FixedSceneSource scenes = SarImagerTests.Fixed(
            (_, _) => 0, [box with { UndersideUpMetres = box.TopUpMetres with { Value = 3995 } }]);
        SarRequest request = Request(100, radar: SarImagerTests.Radar(10_000, 6000, new Velocity(0, 100, 0))) with { PixelSpacingMetres = 4 };
        Target[] vehicles = Many(20);

        SarImage without = await new SarImager(scenes).RenderAsync(request, Token);
        SarImage with = await new SarImager(scenes, targets: new Vehicles(vehicles)).RenderAsync(request, Token);

        Assert.NotEmpty(Changed(without, with));
    }

    // The shape of a vehicle reaches into the ground. Without reflections, the only question whether anything is in the
    // way is that for the vehicle, and on open level ground nothing is.
    [Theory]
    [InlineData(0, 5)]
    [InlineData(0.5, 0)]
    public async Task NoRaysAreWastedOnThePartOfAVehicleInTheGround(double east, double north)
    {
        var tracer = new CountsHidden();
        var imager = new SarImager(
            Level(), options: SarImagerTests.Plain with { MaxReflectionMetres = 0 }, tracer: tracer,
            targets: new Vehicles(Vehicle(1, new TargetSize(16.5, 2.55, 4), 0, 0, east, north)));

        await imager.RenderAsync(Request(100), Token);

        Assert.True(tracer.Asked > 1000);
        Assert.InRange((double)tracer.Hidden / tracer.Asked, 0, 0.05);
    }

    // The radar looks down at 45 degrees from the west. The wall is 30 m high and ends 5 m before the vehicle.
    [Theory]
    [InlineData(-10, false)]
    [InlineData(40, true)]
    public async Task ABuildingHidesAMovingVehicle(double wallEnds, bool visible)
    {
        FixedSceneSource scenes = SarImagerTests.Fixed(
            (_, _) => 0, [LineTracerTests.Box((float)wallEnds - 5, (float)wallEnds, -40, 40, 30)]);
        Target vehicle = Vehicle(1, new TargetSize(4, 2, 1.5), 0, 0, 0, 5);

        SarImage without = await new SarImager(scenes).RenderAsync(Request(100), Token);
        SarImage with = await new SarImager(scenes, targets: new Vehicles(vehicle)).RenderAsync(Request(100), Token);

        Assert.Equal(visible, Changed(without, with).Count > 0);
    }

    // The lorry stands across the line of sight and hides the whole car. It recedes at 10 m/s, so its own echo lies 300 m
    // beside the image.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AVehicleWhoseEchoFallsBesideTheImageStillHidesOneBehindIt(bool lorry)
    {
        Target car = Vehicle(1, new TargetSize(4, 2, 1.5), 0, 0, 0, 0.01);
        Target other = Vehicle(2, new TargetSize(3, 16.5, 8), -5, 0, 10, 0);
        var imager = new SarImager(
            Level(), options: SarImagerTests.Plain with { Brightness = new OnlyMetal() },
            targets: new Vehicles(lorry ? [car, other] : [car]));

        SarImage image = await imager.RenderAsync(Request(60) with { ExposureSeconds = 0.2 }, Token);

        Assert.Equal(!lorry, Sum(image) > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AtEqualDistanceTheSceneHidesTheVehicle(bool touching)
    {
        IRayTracer tracer = touching ? new Touching() : new ProcessorRayTracer();
        var imager = new SarImager(
            Level(), options: SarImagerTests.Plain with { Brightness = new OnlyMetal(), MaxReflectionMetres = 0 },
            tracer: tracer, targets: new Vehicles(Vehicle(1, new TargetSize(4, 2, 1.5), 0, 0, 0, 5))) { VehicleTracer = tracer };

        SarImage image = await imager.RenderAsync(Request(60), Token);

        Assert.Equal(!touching, Sum(image) > 0);
    }

    // The tracer fails before the first ray, among the rays of the vehicles, and after them. Nothing of the first attempt,
    // such as echoes or counted rays, may be left in the second one.
    [Theory]
    [InlineData(0, null)]
    [InlineData(20, null)]
    [InlineData(80, null)]
    [InlineData(80, 30.0)]
    public async Task AfterAFailureTheProcessorMakesTheSameImageWithItsVehicles(int goodBatches, double? orientation)
    {
        SarRequest request = Request(100, orientation);
        SarImage expected = await With(null).RenderAsync(request, Token);
        SarImage image = await With(new FaultyRayTracer(new ProcessorRayTracer(), goodBatches)).RenderAsync(request, Token);

        AssertSamePicture(expected, image);
        Assert.Equal(("processor/1", "processor/1"), (expected.Tracer, image.Tracer));
        Assert.Equal([.. Codes(expected), "sar.tracer-fallback"], Codes(image));

        SarImager With(IRayTracer? tracer) => new(new SarImagerTests.Country(), tracer: tracer, targets: new Vehicles(Many(60)));
    }

    [Fact]
    public async Task ScenesOfVehiclesDoNotGoToTheTracerOfTheApplication()
    {
        var tracer = new SarImagerTests.CountsScenes();
        var imager = new SarImager(new SarImagerTests.Country(), tracer: tracer, targets: new Vehicles(Many(60)));
        SarImage image = await imager.RenderAsync(Request(100), Token);
        Assert.Equal((1, "test"), (tracer.Prepared, image.Tracer));
    }

    // Hills, towers, a turned image, and vehicles on both sides of every edge.
    [Theory]
    [InlineData(null)]
    [InlineData(30.0)]
    public async Task TheNumberOfCoresChangesNoBit(double? orientation)
    {
        Target[] vehicles = Many(60);
        SarRequest request = Request(100, orientation);

        SarImage one = await With(1).RenderAsync(request, Token);
        SarImage more = await With(6).RenderAsync(request, Token);
        SarImage without = await new SarImager(new SarImagerTests.Country()).RenderAsync(request, Token);

        AssertSamePicture(one, more);
        Assert.NotEmpty(Changed(without, one));

        SarImager With(int cores) => new(
            new SarImagerTests.Country(), options: new SarOptions { MaxDegreeOfParallelism = cores }, targets: new Vehicles(vehicles));
    }

    [Fact]
    public async Task WithLittleMemoryTheSameVehiclesAreLeftOutWhateverTheCores()
    {
        // The least memory that the image needs without vehicles, to 10 kB. A little more has room for some of them.
        SarRequest request = Request(100);
        (long low, long high) = (0, 2_000_000_000);
        while (high - low > 10_000)
        {
            long middle = (low + high) / 2;
            try
            {
                await With(middle, 1).RenderAsync(request, Token);
                high = middle;
            }
            catch (RequestTooLargeException)
            {
                low = middle;
            }
        }

        Target[] vehicles = Many(60);
        SarImage one = await With(high + 300_000, 1, vehicles).RenderAsync(request, Token);
        SarImage more = await With(high + 300_000, 6, vehicles).RenderAsync(request, Token);
        SarImage all = await With(2_000_000_000, 6, vehicles).RenderAsync(request, Token);
        SarImage none = await With(2_000_000_000, 6).RenderAsync(request, Token);

        AssertSamePicture(one, more);
        Assert.Equal([LeftOut, ShadowsLeftOut], Codes(one));
        Assert.Equal(one.Info.Notices, more.Info.Notices);
        Assert.Empty(all.Info.Notices);
        Assert.NotEmpty(Changed(none, one));
        Assert.NotEmpty(Changed(all, one));

        static SarImager With(long bytes, int cores, params Target[] vehicles) => new(
            Level(), options: new SarOptions { MaxMemoryBytes = bytes, MaxDegreeOfParallelism = cores },
            targets: new Vehicles(vehicles));
    }

    [Fact]
    public async Task AThousandVehiclesAreDrawnAndTheLastOnesLeftOut()
    {
        // The source gives them in the wrong order.
        var size = new TargetSize(1, 1, 1);
        Target[] vehicles = [.. Enumerable.Range(0, 1001)
            .Select(i => Vehicle((ulong)i, size, (i % 40) - 20, (i / 40) - 12, 0, 1)).Reverse()];

        SarImage tooMany = await With(vehicles);
        SarImage thousand = await With(vehicles[1..]);

        Assert.Equal([LeftOut, ShadowsLeftOut], Codes(tooMany));
        Assert.StartsWith("1 moving", tooMany.Info.Notices[0].Text, StringComparison.Ordinal);
        Assert.StartsWith("The shadows of 1 ", tooMany.Info.Notices[1].Text, StringComparison.Ordinal);
        Assert.Empty(thousand.Info.Notices);
        AssertSamePicture(thousand, tooMany);

        static Task<SarImage> With(Target[] vehicles) =>
            new SarImager(Level(), targets: new Vehicles(vehicles)).RenderAsync(Request(60), Token);
    }

    // The echo lies 60 m * 15 / 20.1 = 44.8 m from the vehicle, and half its distance is 42.4 m.
    [Theory]
    [InlineData(15, true)]
    [InlineData(13, false)]
    public async Task AVehicleTooFastForTheAircraftIsLeftOut(double speed, bool tooFast)
    {
        PlatformState radar = SarImagerTests.Radar(60, 60, new Velocity(0, 20.1, 0));
        SarRequest request = Request(60, radar: radar);

        // Its shadow stays, so only the metal counts.
        SarOptions options = SarImagerTests.Plain with { Brightness = new OnlyMetal() };
        SarImage image = await new SarImager(
            Level(), options: options, targets: new Vehicles(Vehicle(1, new TargetSize(4, 2, 1.5), 10, 22, speed, 0))).RenderAsync(request, Token);
        SarImage without = await new SarImager(Level(), options: options).RenderAsync(request, Token);

        Assert.Equal(tooFast ? [LeftOut] : [], Codes(image));
        Assert.Equal(tooFast, Changed(without, image).Count == 0);
    }

    [Theory]
    [InlineData(32, false)]
    [InlineData(40, true)]
    public async Task AShortenedExposureIsReportedIfAVehicleIsDrawn(double seconds, bool isShortened)
    {
        SarRequest request = Request(60) with { ExposureSeconds = seconds };

        SarImage image = await new SarImager(
            Level(), targets: new Vehicles(Vehicle(1, new TargetSize(4, 2, 1.5), 0, 0, 0, 1))).RenderAsync(request, Token);

        Assert.Equal(isShortened ? ["sar.exposure-shortened"] : [], Codes(image));
    }

    // The country's ground reaches 16 m and its towers 60 m.
    [Theory]
    [InlineData(4, null, 1)]
    [InlineData(100, null, 2)]
    [InlineData(4, 200.0, 2)]
    public async Task AMovingVehicleHigherThanExpectedWidensTheScene(double height, double? ownHeight, int times)
    {
        var source = new Vehicles(Vehicle(1, new TargetSize(4, 2, height), 0, 0, 0, 5, ownHeight: ownHeight));

        await new SarImager(new SarImagerTests.Country(), targets: source).RenderAsync(Request(60), Token);

        // The last question is that for the vehicles around the scene.
        Assert.Equal(times + 1, source.Asked.Count);
    }

    // Its echo must not depend on which part of the country an image shows. The first vehicle is cut by the edge along the
    // path. The second one drives through both edges in slant range, about one column in each step, and
    // neighbouring columns differ by up to 9 percent. Its echo lies about 60 m back, in the middle of the image.
    [Theory]
    [InlineData(RangeProjection.Ground)]
    [InlineData(RangeProjection.Slant)]
    public async Task AVehicleLooksTheSameInALargerImageOfTheSeries(RangeProjection projection)
    {
        bool slant = projection == RangeProjection.Slant;
        SarRequest small = slant
            ? Request(60, radar: SarImagerTests.Radar(300, 900, new Velocity(0, 100, 0))) with
            {
                Projection = projection, PixelSpacingMetres = 3, ExposureSeconds = 8,
            }
            : Request(60);
        SarRequest large = small with
        {
            Area = RequestConvention.Default.ToSarArea(
                new SarInputs { CentrePoint = Centre, SwathWidthMetres = 100, AlongTrackLengthMetres = 100 },
                small.Area.Series).Value,
        };
        Target vehicle = slant
            ? Vehicle(1, new TargetSize(16.5, 12, 4), 0, 60, 20, 0)
            : Vehicle(1, new TargetSize(16.5, 2.55, 4), 3, 28, 0.3, 3);

        Assert.True(AssertSamePlace(await Render(small), await Render(large)) > (slant ? 10 : 100));

        Task<SarImage> Render(SarRequest request) => new SarImager(
            Level(), options: SarImagerTests.Plain with { Brightness = new OnlyMetal() }, targets: new Vehicles(vehicle))
            .RenderAsync(request with { ResolutionMetres = 0 }, Token);
    }

    /// <summary>Compares an image with the same place in a larger one of the series, pixel by pixel.</summary>
    /// <returns>Number of pixels that are not dark.</returns>
    internal static int AssertSamePlace(SarImage one, SarImage other)
    {
        PixelPosition corner = other.Grid.ToPixel(one.Grid.ToGeographic(new PixelPosition(0.5, 0.5)));
        (int down, int right) = ((int)Math.Floor(corner.Row), (int)Math.Floor(corner.Column));
        int lit = 0;
        for (int row = 0; row < one.Grid.Rows; row++)
        {
            for (int column = 0; column < one.Grid.Columns; column++)
            {
                float expected = one.Intensity.Span[(row * one.Grid.Columns) + column];
                float actual = other.Intensity.Span[((row + down) * other.Grid.Columns) + column + right];
                Assert.Equal(expected, actual, expected * 1e-3);
                lit += expected > 0 ? 1 : 0;
            }
        }

        return lit;
    }

    [Fact]
    public async Task AVehicleWithoutAUsableVelocityIsRefused()
    {
        var imager = new SarImager(Level(), targets: new Vehicles(Vehicle(1, new TargetSize(4, 2, 1.5), 0, 0, double.NaN, 0)));

        await Assert.ThrowsAsync<InvalidRequestException>(() => imager.RenderAsync(Request(60), Token));
    }

    internal static GeoPoint At(double east, double north) => Frame.ToGeographic(new LocalPoint(east, north, 0)).Point;

    internal static SarRequest Request(double width, double? orientation = null, PlatformState? radar = null) => new()
    {
        Area = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = Centre, SwathWidthMetres = width, OrientationDegrees = orientation },
            radar ?? SarImagerTests.Radar(3000, 3000, new Velocity(0, 100, 0)), 0).Value,
        PixelSpacingMetres = 0.5,
    };

    private static FixedSceneSource Level()
    {
        var parts = new SceneParts
        {
            Frame = Frame, Credits = CreditSet.None,
            Terrain = GroundGrid.Create(new TerrainLayout(-3000, -3000, 6000, 2, 2), [0, 0, 0, 0], new VerticalDatum("test")),
        };
        return new FixedSceneSource(Scene.Create(parts));
    }

    // Speeds up to 36 m/s, as a source may give them, in and around an image 100 m wide.
    private static Target[] Many(int count)
    {
        var random = new Random(5);
        return [.. Enumerable.Range(1, count).Select(i => Vehicle(
            (ulong)i, new TargetSize(4 + (random.NextDouble() * 12), 2, 1.5 + (random.NextDouble() * 2.5)),
            (random.NextDouble() * 130) - 65, (random.NextDouble() * 130) - 65,
            (random.NextDouble() * 6) - 3, (random.NextDouble() * 72) - 36))];
    }

    /// <summary>One state, at the centre time. <see cref="Vehicles"/> moves it from there.</summary>
    internal static Target Vehicle(
        ulong id, TargetSize size, double atEast, double atNorth, double east, double north, double braking = 0,
        double? ownHeight = null)
    {
        GeoPoint place = At(atEast, atNorth);
        double heading = Math.Atan2(east, north) * 180 / Math.PI;
        return new Target(
            id, TargetType.Ground, size,
            [
                new TargetState(
                    new GeoPosition(place.LatitudeDegrees, place.LongitudeDegrees, ownHeight ?? 0, VerticalReference.MeanSeaLevel),
                    new Velocity(east, north, 0), new Acceleration(-braking, 0, 0), double.IsNaN(heading) ? 0 : heading),
            ])
        {
            StandsOnGround = ownHeight is null,
        };
    }

    // Centres of the pixels that differ, from the vehicle's place at the centre time.
    internal static List<LocalPoint> Changed(SarImage without, SarImage with)
    {
        ReadOnlySpan<float> before = without.Intensity.Span;
        ReadOnlySpan<float> after = with.Intensity.Span;
        var changed = new List<LocalPoint>();
        for (int i = 0; i < before.Length; i++)
        {
            if (before[i] != after[i])
            {
                GeoPoint point = with.Grid.ToGeographic(
                    new PixelPosition((i / with.Grid.Columns) + 0.5, (i % with.Grid.Columns) + 0.5));
                changed.Add(Frame.ToLocal(new GeoPosition(
                    point.LatitudeDegrees, point.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel)));
            }
        }

        return changed;
    }

    internal static double Sum(SarImage image)
    {
        double sum = 0;
        foreach (float value in image.Intensity.Span)
        {
            sum += value;
        }

        return sum;
    }

    internal static string[] Codes(SarImage image) => [.. image.Info.Notices.Select(notice => notice.Code)];

    internal static void AssertSamePicture(SarImage expected, SarImage actual)
    {
        Assert.True(expected.Intensity.Span.SequenceEqual(actual.Intensity.Span));
        Assert.True(expected.Mask.Span.SequenceEqual(actual.Mask.Span));
    }

    internal sealed class OnlyMetal : IBrightnessProfile
    {
        public string Name => "only metal";

        public double EchoPerBeamArea(SurfaceClass material, double cosine) => material == SurfaceClass.Metal ? 1 : 0;

        public double ReflectedShare(SurfaceClass material) => 0;
    }

    /// <summary>Counts how often it is asked whether the static scene is in the way, and how often it is.</summary>
    private sealed class CountsHidden : IRayTracer
    {
        private readonly ProcessorRayTracer _inner = new();
        private long _asked;
        private long _hidden;

        public string Name => _inner.Name;

        public long Asked => _asked;

        public long Hidden => _hidden;

        public async ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct)
        {
            IRayScene scene = await _inner.PrepareAsync(geometry, ct);
            return geometry.Terrain is null ? scene : new Counted(this, scene);
        }

        private sealed class Counted(CountsHidden owner, IRayScene inner) : IRayScene
        {
            public int PreferredBatchSize => inner.PreferredBatchSize;

            public long SizeBytes => inner.SizeBytes;

            public async ValueTask TraceAsync(
                ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct)
            {
                await inner.TraceAsync(rays, hits, query, ct);
                if (query == RayQuery.AnyHit)
                {
                    int hidden = 0;
                    foreach (RayHit hit in hits.Span[..rays.Length])
                    {
                        hidden += hit.IsMiss ? 0 : 1;
                    }

                    Interlocked.Add(ref owner._asked, rays.Length);
                    Interlocked.Add(ref owner._hidden, hidden);
                }
            }

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }

    /// <summary>A scene with a surface exactly where each ray meets the vehicle.</summary>
    private sealed class Touching : IRayTracer
    {
        private readonly ProcessorRayTracer _inner = new();
        private readonly ConcurrentDictionary<(Vector3 Origin, Vector3 Direction), float> _distances = new();

        public string Name => _inner.Name;

        public async ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct) =>
            new Prepared(this, await _inner.PrepareAsync(geometry, ct), geometry.Terrain is null);

        private sealed class Prepared(Touching owner, IRayScene inner, bool isVehicle) : IRayScene
        {
            public int PreferredBatchSize => inner.PreferredBatchSize;

            public long SizeBytes => inner.SizeBytes;

            public async ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct)
            {
                await inner.TraceAsync(rays, hits, query, ct);
                for (int i = 0; i < rays.Length; i++)
                {
                    Ray ray = rays.Span[i];
                    if (isVehicle && !hits.Span[i].IsMiss)
                    {
                        owner._distances[(ray.Origin, ray.Direction)] = hits.Span[i].Distance;
                    }
                    else if (!isVehicle && query == RayQuery.AnyHit
                        && owner._distances.TryGetValue((ray.Origin, ray.Direction), out float distance) && distance < ray.MaximumDistance)
                    {
                        hits.Span[i] = new RayHit(distance, 0, 0, 0);
                    }
                }
            }

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }

    /// <summary>
    /// Moves vehicles from the Unix epoch with the acceleration of their state. Like a real source it gives only those that
    /// are in the area at any of the times.
    /// </summary>
    internal sealed class Vehicles(params Target[] targets) : ITargetSource
    {
        public List<TargetQuery> Asked { get; } = [];

        public IReadOnlyList<SeedUse> Seeds => [];

        public ValueTask<SourceResult<Target>> GetTargetsAsync(TargetQuery query, CancellationToken ct)
        {
            Asked.Add(query);
            return new(new SourceResult<Target>(
                [.. targets.Select(target => target with { States = [.. query.Times.Select(time => Moved(target.States[0], time))] })
                    .Where(target => target.States.Any(state => query.Area.Contains(state.Position.Point)))],
                CreditSet.None, []));
        }

        internal static TargetState Moved(TargetState state, DateTimeOffset time)
        {
            double t = (time - DateTimeOffset.UnixEpoch).TotalSeconds;
            (Velocity velocity, Acceleration acceleration) = (state.Velocity, state.Acceleration);
            LocalPoint start = Frame.ToLocal(state.Position);
            double east = velocity.EastMetresPerSecond;
            double braking = acceleration.EastMetresPerSecondSquared;
            GeoPoint place = double.IsNaN(east)
                ? state.Position.Point
                : At(start.EastMetres + (east * t) + (braking * t * t / 2), start.NorthMetres + (velocity.NorthMetresPerSecond * t));
            return state with
            {
                Position = new GeoPosition(
                    place.LatitudeDegrees, place.LongitudeDegrees, state.Position.HeightMetres, VerticalReference.MeanSeaLevel),
                Velocity = velocity with { EastMetresPerSecond = east + (braking * t) },
            };
        }
    }
}
