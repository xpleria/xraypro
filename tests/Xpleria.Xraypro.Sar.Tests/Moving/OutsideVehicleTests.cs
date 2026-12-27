using System.Collections.Concurrent;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Moving;
using Xpleria.Xraypro.Sar.Tests.Imaging;
using Xpleria.Xraypro.Sar.Tracing;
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
        Assert.True(AssertSamePlace(small, large) > 0);
    }

    // The aircraft flies at 40 m/s. The vehicle recedes at 18 m/s and gets 2 m/s faster every second. From 20.9 m/s on its
    // echo is displaced by more than half its distance and is not drawn.
    // At 19.6 m/s the echo lies 10,015 * 19.6 / 40 = 4,900 m back. At 24 m/s it would lie 6,038 m back, and the vehicle is
    // too far behind that small image to be looked for, but not too far behind the larger one.
    [Theory]
    [InlineData(-1285, -4900, -1285, 300, 300, true)]
    [InlineData(-2040, -6038, -1660, 900, 200, false)]
    public async Task ForASlowAircraftASmallImageShowsTheSameEchoAsALargerOne(
        double east, double north, double largeEast, double largeWidth, double largeLength, bool visible)
    {
        Target vehicle = Vehicle(1, Car, 0, 0, 18, 0, braking: -2);

        SarImage small = await Imager(new Land(), vehicle)
            .RenderAsync(Request(east, north, 100, flight: 40) with { ExposureSeconds = 16 }, Token);
        SarImage large = await Imager(new Land(), vehicle)
            .RenderAsync(Request(largeEast, north, largeWidth, largeLength, 40) with { ExposureSeconds = 16 }, Token);

        Assert.Equal(visible, AssertSamePlace(small, large) > 0);

        // No echo is weaker without a word.
        Assert.Equal([LeftOut], Codes(large));
        Assert.StartsWith("1 moving", large.Info.Notices[0].Text, StringComparison.Ordinal);
        if (visible)
        {
            Assert.Equal([LeftOut], Codes(small));
        }
    }

    // A vehicle outside the image alone needs a fifth of the rays that the image needs.
    [Fact]
    public async Task TooManyRaysAreRefusedBeforeAVehicleFromOutsideIsTraced()
    {
        SarRequest request = Request(-50, 1000, 100);
        long rays = Imager(new Land()).Estimate(request).Rays;
        var tracer = new Watched();
        var imager = new SarImager(
            new Land(), options: OnlyVehicles with { MaxRays = rays * 21 / 20 }, tracer: tracer,
            targets: new Vehicles(Vehicle(1, Car, 0, 0, -10, 0)));

        RequestTooLargeException refusal = await Assert.ThrowsAsync<RequestTooLargeException>(() => imager.RenderAsync(request, Token));

        Assert.Contains("MaxRays allows", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(0, tracer.VehicleScenes);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(2_000_000_000, false)]
    public async Task AVehicleIsLeftOutIfItsPreparedSceneTakesTooMuchMemory(long bytes, bool visible)
    {
        SarImage image = await new SarImager(
            new Land(), options: OnlyVehicles, tracer: new Watched { FirstSceneBytes = bytes },
            targets: new Vehicles(Vehicle(1, Car, 0, 0, -10, 0))).RenderAsync(Request(-50, 1000, 100), Token);

        Assert.Equal(visible, Sum(image) > 0);
        Assert.Equal(visible ? [] : [LeftOut], Codes(image));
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
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task WithoutDataAroundItAVehicleIsLeftOutAndTheImageStays(bool heights, bool tooLarge)
    {
        GeoPoint place = At(0, 0);
        var land = new Land { NoHeights = heights ? place : null, NoScene = place, IsTooLarge = tooLarge };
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

    // Calculated on the design page for a near edge 9,000 m and a far edge 10,000 m away, without the smear of
    // 2 * 36 m/s for each second.
    [Theory]
    [InlineData(0, 100, 2, 1, 775, 3879)]
    [InlineData(0, 20, 2, 0, 1715, 6046)]
    [InlineData(0, 100, 32, 267, 1706, 4286)]
    [InlineData(3, 100, 2, 1, 814, 3984)]
    [InlineData(3, 20, 2, 0, 1715, 6046)]
    [InlineData(3, 100, 32, 267, 1768, 4398)]
    public void TheSearchAreaIsAsCalculated(double climb, double speed, double seconds, double before, double behind, double beside)
    {
        ImagePlacement placement = ImagePlacement.Create(Request(-500, 0, 1000, flight: speed).Area, 1, RangeProjection.Ground);

        GeoBounds search = placement.Search(0, 0, 0, 0, 36, climb, speed, seconds, 0.5, 0);

        LocalPoint corner = Local(new GeoPoint(search.NorthDegrees, search.EastDegrees));
        LocalPoint other = Local(new GeoPoint(search.SouthDegrees, search.WestDegrees));
        Assert.Equal(behind, corner.EastMetres, 5.0);
        Assert.Equal(500 + beside + (72 * seconds), corner.NorthMetres, 5.0);
        Assert.Equal(-500 - beside - (72 * seconds), other.NorthMetres, 5.0);
        Assert.Equal(-1000 - before, other.EastMetres, 5.0);
    }

    // The margin towards the radar ends at the point below it, 10,000 m west of the middle of the series. The area is a
    // rectangle in degrees, so it is narrowest in the north. Seen from the middle, the radar itself is 4.7 m farther away
    // than the point below it, because the ground curves.
    [Fact]
    public void TheSearchAreaEndsBelowTheRadar()
    {
        ImagePlacement placement = ImagePlacement.Create(Request(-8500, 0, 1000).Area, 1, RangeProjection.Ground);

        GeoBounds search = placement.Search(0, 0, 0, 0, 36, 3, 100, 32, 0.5, 10);

        Assert.Equal(-10_000, Local(new GeoPoint(search.NorthDegrees, search.WestDegrees)).EastMetres, 5.0);
    }

    // Tries places, headings, speeds and climbs one by one with the two rules of the design page: an echo keeps the distance from
    // the radar and the change of that distance. It uses neither the formula of the search area nor the library's rule.
    // The last number is a distance behind the far edge at which a vehicle must be found, so that the trial proves something.
    [Theory]
    [InlineData(-500, 100, 2, 750)]
    [InlineData(-500, 100, 32, 1400)]
    [InlineData(-500, 50, 32, 0)]
    [InlineData(-500, 20, 2, 1500)]
    [InlineData(-500, 20, 32, 1500)]
    [InlineData(-6500, 100, 32, 0)]
    [InlineData(-6500, 50, 32, 0)]
    [InlineData(-8500, 100, 32, 0)]
    public void NoPlaceWithAnEchoInTheImageLiesOutsideTheSearchArea(double atEast, double flight, double seconds, double atLeast)
    {
        const double Height = 3000;
        const double Half = 500;
        (double near, double far) = (10_000 + atEast - Half, 10_000 + atEast + Half);
        ImagePlacement placement = ImagePlacement.Create(Request(atEast, 0, 2 * Half, flight: flight).Area, 1, RangeProjection.Ground);
        GeoBounds search = placement.Search(0, 0, 0, 0, 36, 3, flight, seconds, 0.5, 0);
        LocalPoint low = Local(new GeoPoint(search.SouthDegrees, search.WestDegrees));
        LocalPoint high = Local(new GeoPoint(search.NorthDegrees, search.EastDegrees));

        // The rectangle in degrees is narrowest in the north, so both sides are measured there.
        double west = Local(new GeoPoint(search.NorthDegrees, search.WestDegrees)).EastMetres;

        (double nearest, double farthest, double beside) = (near, far, 0);
        for (int part = -2; part <= 2; part++)
        {
            double time = part * seconds / 4;
            for (int turn = 0; turn < 720; turn++)
            {
                (double sine, double cosine) = Math.SinCos(turn * Math.PI / 360);
                for (int trial = 0; trial < 9; trial++)
                {
                    (int speed, int climb) = (((trial / 3) + 1) * 12, ((trial % 3) - 1) * 3);
                    (double away, double along) = (speed * sine, speed * cosine);

                    // From the radar to the vehicle, along the path. They are abeam at the time 0.
                    double ahead = (along - flight) * time;
                    for (double across = 10; across < 2 * far; across += 10)
                    {
                        // A standing point this far ahead comes closer at the same rate.
                        double seen = -((ahead * (along - flight)) + (across * away) - (Height * climb)) / flight;
                        double shift = seen - ahead;
                        double ground = (across * across) + (ahead * ahead) - (seen * seen);
                        if (Math.Abs(shift) <= 0.5 * Math.Sqrt((across * across) + (Height * Height))
                            && ground >= near * near && ground <= far * far)
                        {
                            (nearest, farthest) = (Math.Min(nearest, across), Math.Max(farthest, across));
                            beside = Math.Max(beside, Math.Abs(shift));
                        }
                    }
                }
            }
        }

        // The rounding of the corners is below 5 m, as in the test above.
        Assert.True(farthest - far >= atLeast);
        Assert.InRange(nearest - 10_000, west - 5, high.EastMetres + 5);
        Assert.InRange(farthest - 10_000, west - 5, high.EastMetres + 5);
        Assert.InRange(Half + beside, 0, high.NorthMetres + 5);
        Assert.InRange(-Half - beside, low.NorthMetres - 5, 0);
    }

    // Seen from the radar both have the same distance and the same change of distance, but it looks to the east only.
    [Theory]
    [InlineData(0, -10, true)]
    [InlineData(-20_000, 10, false)]
    public async Task AVehicleOnTheOtherSideOfThePathIsNotExpected(double atEast, double east, bool canAppear)
    {
        SarArea area = Request(-50, 1000, 100).Area;
        Exposure exposure = Exposure.Of(2);
        MovingVehicles expected = await Expected(area, ImagePlacement.Create(area, 1, RangeProjection.Ground), exposure);

        Assert.Equal((canAppear, false), expected.Expect(During(Vehicle(1, Car, atEast, 0, east, 0), exposure), 0, 0));
    }

    // In the last row the search area ends below the radar, and some vehicles are on the other side of the path.
    [Theory]
    [InlineData(0, 20, 2, 100_000)]
    [InlineData(0, 100, 2, 100_000)]
    [InlineData(0, 50, 32, 20_000)]
    [InlineData(0, 100, 32, 20_000)]
    [InlineData(-8500, 100, 32, 20_000)]
    public async Task EveryVehicleWhoseEchoIsInTheImageIsInTheSearchArea(double atEast, double flight, double seconds, int count)
    {
        SarArea area = Request(atEast, 0, 1000, flight: flight).Area;
        ImagePlacement placement = ImagePlacement.Create(area, 1, RangeProjection.Ground);
        Exposure exposure = Exposure.Of(seconds);
        MovingVehicles expected = await Expected(area, placement, exposure);
        GeoBounds search = placement.Search(
            0, 1.5, 0, 3, 36, 3, flight, seconds, MovingVehicles.GreatestDisplacement, MovingVehicles.GreatestHalfDiagonal);
        var random = new Random(3);
        int inImage = 0;
        for (int i = 0; i < count; i++)
        {
            double heading = random.NextDouble() * 2 * Math.PI;
            double speed = Math.Sqrt(random.NextDouble()) * 36;
            Target vehicle = Vehicle(
                1, new TargetSize(1, 1, 1.5), atEast + (random.NextDouble() * 6000) - 2000, (random.NextDouble() * 20_000) - 10_000,
                speed * Math.Sin(heading), speed * Math.Cos(heading));
            vehicle = During(vehicle, exposure);

            // With a climb of its own the source says exactly where the echo lies.
            double climb = (random.NextDouble() * 6) - 3;
            Target climbing = vehicle with
            {
                States = [.. vehicle.States.Select(state => state with { Velocity = state.Velocity with { UpMetresPerSecond = climb } })],
            };
            if (expected.Expect(climbing, 0, 0).CanAppear)
            {
                inImage++;
                Assert.True(expected.Expect(vehicle, 0, 0).CanAppear);
                Assert.Contains(vehicle.States, state => search.Contains(state.Position.Point));
            }
        }

        Assert.True(inImage > 100);
    }

    // The distance to a climbing vehicle is smallest at some height between the lowest and the highest ground.
    [Fact]
    public async Task AVehicleIsExpectedForEveryHeightOfTheGroundBetweenTheEnds()
    {
        SarArea area = Request(0, 0, 1000, flight: 20).Area;
        Exposure exposure = Exposure.Of(2);
        MovingVehicles expected = await Expected(area, ImagePlacement.Create(area, 1, RangeProjection.Ground), exposure);
        var random = new Random(3);
        int inImage = 0;
        for (int i = 0; i < 100_000; i++)
        {
            double heading = random.NextDouble() * 2 * Math.PI;
            double speed = random.NextDouble() * 36;
            Target vehicle = During(
                Vehicle(
                    1, new TargetSize(1, 1, 1.5), (random.NextDouble() * 4000) - 500, (random.NextDouble() * 14_000) - 7000,
                    speed * Math.Sin(heading), speed * Math.Cos(heading)),
                exposure);
            double climb = random.Next(2) == 0 ? -3 : 3;
            Target climbing = vehicle with
            {
                States = [.. vehicle.States.Select(state => state with { Velocity = state.Velocity with { UpMetresPerSecond = climb } })],
            };
            double height = 2000 + (random.NextDouble() * 990);
            if (expected.Expect(climbing, height, height).CanAppear)
            {
                inImage++;
                Assert.True(expected.Expect(climbing, 0, 9000).CanAppear, $"own climb {climb}, height {height}, {vehicle.States[0]}");
                Assert.True(expected.Expect(vehicle, 0, 9000).CanAppear, $"climb {climb}, height {height}, {vehicle.States[0]}");
            }
        }

        Assert.True(inImage > 100, $"only {inImage}");
    }

    // On the curved Earth, ground 2,900 m higher lies up to 2 m farther from the middle of the frame. The test looks for the
    // last place from which a level vehicle still appears, and asks there again without knowing the height.
    [Theory]
    [InlineData(8)]
    [InlineData(-8)]
    public async Task AtTheEdgeOfTheImageTheHighestGroundCountsWhereItReallyLies(double east)
    {
        const double Height = 2900;
        SarArea area = Request(0, 0, 1000, flight: 20).Area;
        Exposure exposure = Exposure.Of(2);
        MovingVehicles expected = await Expected(area, ImagePlacement.Create(area, 1, RangeProjection.Ground), exposure);
        double middle = Enumerable.Range(-700, 1401).Select(i => i * 10.0).Where(north => Appears(north, Height)).Average();
        Assert.True(Math.Abs(middle) > 3000, $"middle {middle}");

        foreach (int side in new[] { -1, 1 })
        {
            (double inside, double outside) = (middle, middle + (side * 3000));
            Assert.True(Appears(inside, Height) && !Appears(outside, Height));
            while (Math.Abs(outside - inside) > 0.01)
            {
                double between = (inside + outside) / 2;
                (inside, outside) = Appears(between, Height) ? (between, outside) : (inside, between);
            }

            Assert.True(Appears(inside, 0, 9000), $"side {side}, {inside} m north");
        }

        bool Appears(double north, double lowest, double? highest = null)
        {
            Target vehicle = During(Vehicle(1, new TargetSize(1, 1, 1.5), 1400, north, east, 0), exposure);
            return expected.Expect(
                vehicle with { States = [.. vehicle.States.Select(state => state with { RoadLeavesTerrain = true })] },
                lowest, highest ?? lowest).CanAppear;
        }
    }

    // The image is 13 km from the middle of the series and the radar 10 km on the other side. The Earth has curved away by 13 m
    // and 8 m there, so ground up to 5 m higher above the sea than the radar still lies below it in the frame.
    [Theory]
    [InlineData(3)]
    [InlineData(-3)]
    public async Task FarAwayGroundHigherAboveTheSeaThanTheRadarCanStillBeBelowIt(double climb)
    {
        SarArea area = Request(13_000, 0, 1000, flight: 20).Area;
        Exposure exposure = Exposure.Of(0.2);
        MovingVehicles expected = await Expected(area, ImagePlacement.Create(area, 1, RangeProjection.Ground), exposure);
        int inImage = 0;
        for (double north = -700; north <= 700; north += 0.125)
        {
            Target vehicle = During(Vehicle(1, new TargetSize(1, 1, 0.1), 13_000, north, 0, 0.01), exposure);
            Target climbing = vehicle with
            {
                States = [.. vehicle.States.Select(state => state with { Velocity = state.Velocity with { UpMetresPerSecond = climb } })],
            };
            if (expected.Expect(climbing, 3004.5, 3004.5).CanAppear)
            {
                inImage++;
                Assert.True(expected.Expect(climbing, 0, 9000).CanAppear, $"{north} m north");
            }
        }

        Assert.InRange(inImage, 7900, 8200);
    }

    // The radar flies 10,000 m west of the middle. The place reaches 5 m beyond the point below it.
    [Fact]
    public void AVehicleAlmostBelowTheRadarKeepsTheGroundAroundIt()
    {
        ImagePlacement placement = ImagePlacement.Create(Request(-8900, 0, 1000).Area, 1, RangeProjection.Ground);
        GroundPart inFront = placement.WithFront(new GroundPart(0, 1, 0, 1), 0, 4000);
        Assert.InRange(inFront.Near, -10_010, -9_990);
        var place = new GroundPart(inFront.Near - 5, inFront.Near + 25, -15, 15);

        Assert.Equal(place, placement.WithFront(place, 0, 20));
    }

    // The near edge is 600 m from the path. The middle of the lorry is 594 m from it, but its front reaches into the image.
    [Fact]
    public async Task ALorryThatReachesIntoTheImageIsInTheSearchArea()
    {
        SarArea area = Request(-8900, 0, 1000).Area;
        ImagePlacement placement = ImagePlacement.Create(area, 1, RangeProjection.Ground);
        Exposure exposure = Exposure.Of(0.2);
        Target lorry = During(Vehicle(1, new TargetSize(16.5, 2.55, 4), -9406, 0, 0.01, 0), exposure);

        GeoBounds search = placement.Search(
            0, 10, 0, 0, 36, 3, 100, 0.2, MovingVehicles.GreatestDisplacement, MovingVehicles.GreatestHalfDiagonal);

        Assert.Equal((true, false), (await Expected(area, placement, exposure)).Expect(lorry, 0, 0));
        Assert.True(search.Contains(lorry.States[0].Position.Point));
    }

    [Fact]
    public async Task AVehicleThatOnlyHidesOthersTakesNoMemoryFromAnEcho()
    {
        SarArea area = Request(0, 0, 60).Area;
        ImagePlacement placement = ImagePlacement.Create(area, 1, RangeProjection.Ground);
        Exposure exposure = Exposure.Of(0.2);
        Target car = During(Vehicle(1, Car, 0, 0, 0, 0.01), exposure);
        Target other = During(Vehicle(2, new TargetSize(3, 16.5, 8), -5, 0, 10, 0), exposure);
        MovingVehicles one = await Expected(area, placement, exposure, car);
        MovingVehicles both = await Expected(area, placement, exposure, car, other);

        Assert.Equal((1, 1), (one.Count, both.Count));
        Assert.Equal(one.SizeBytes, both.SizeBytes);
        both.KeepOthers(int.MaxValue);
        Assert.True(both.SizeBytes > one.SizeBytes);
    }

    // Knows the image and the vehicles in it.
    private static async Task<MovingVehicles> Expected(
        SarArea area, ImagePlacement placement, Exposure exposure, params Target[] vehicles)
    {
        SceneRequest request = SceneLoader.Request(area.Series, 1, SceneFootprint.FromQuad(placement.Outline(0)), null);
        Scene scene = await new Land().GetSceneAsync(
            new SceneRequest
            {
                Frame = request.Frame, RequestedArea = request.RequestedArea, LoadedArea = placement.Loaded(0, 10, 0, 0),
                SmallestDetailMetres = request.SmallestDetailMetres, Time = request.Time,
            },
            Token);
        return MovingVehicles.Choose(
            scene, SceneMesh.Create(scene, 1, Token), placement.ToFrame(0, 1.5, ct: Token), area.Series.Geometry, exposure, vehicles,
            MovingVehicles.Most, int.MaxValue, Token);
    }

    private static Target During(Target vehicle, Exposure exposure) => vehicle with
    {
        States = [.. Enumerable.Range(0, exposure.Moments).Select(moment => Vehicles.Moved(
            vehicle.States[0], DateTimeOffset.UnixEpoch + TimeSpan.FromSeconds(exposure.Offset(moment))))],
    };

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

        /// <summary>Whether the reason is that the area is too large, not that there are no data.</summary>
        public bool IsTooLarge { get; init; }

        /// <summary>A scene that holds this place names a source.</summary>
        public GeoPoint? NamedAt { get; init; }

        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct) => throw new NotSupportedException();

        // The bounds for the image itself reach to the point below the radar and are always known.
        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct) =>
            NoHeights is GeoPoint place && request.LoadedArea.Contains(place)
                ? throw Refusal()
                : new(new HeightExtent(0, 0, solids.Select(solid => 60.0).Append(0).Max()));

        public ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
        {
            GeoBounds area = request.LoadedArea;
            if (NoScene is GeoPoint place && area.Contains(place))
            {
                throw Refusal();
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

        private Exception Refusal() => IsTooLarge
            ? new RequestTooLargeException("the area is too large.")
            : new DataUnavailableException("land", "nothing here.", false);
    }

    /// <summary>
    /// Counts the scenes that hold only vehicles, and can state another size for the first of the others. That is the small
    /// scene of a vehicle, because the scene of the image is prepared after it.
    /// </summary>
    private sealed class Watched : IRayTracer
    {
        private readonly ProcessorRayTracer _inner = new();
        private int _vehicleScenes;
        private int _others;

        public string Name => _inner.Name;

        public int VehicleScenes => _vehicleScenes;

        public long FirstSceneBytes { get; init; }

        public async ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct)
        {
            IRayScene scene = await _inner.PrepareAsync(geometry, ct);
            if (geometry.Terrain is null)
            {
                Interlocked.Increment(ref _vehicleScenes);
                return scene;
            }

            return Interlocked.Increment(ref _others) == 1 && FirstSceneBytes > 0 ? new Sized(scene, FirstSceneBytes) : scene;
        }

        private sealed class Sized(IRayScene inner, long bytes) : IRayScene
        {
            public int PreferredBatchSize => inner.PreferredBatchSize;

            public long SizeBytes => bytes;

            public ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct) =>
                inner.TraceAsync(rays, hits, query, ct);

            public ValueTask DisposeAsync() => inner.DisposeAsync();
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
