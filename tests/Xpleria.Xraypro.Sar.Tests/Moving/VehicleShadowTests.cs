using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Appearance;
using Xpleria.Xraypro.Sar.Tests.Imaging;
using static Xpleria.Xraypro.Sar.Tests.Moving.MovingVehicleTests;

namespace Xpleria.Xraypro.Sar.Tests.Moving;

/// <summary>What moving vehicles hide of the scene.</summary>
public sealed class VehicleShadowTests
{
    private static readonly TargetSize Car = new(4.5, 1.8, 1.5);
    private static readonly TargetSize Lorry = new(16.5, 2.5, 4);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The example of the design page: a car 4.5 m long at 10 m/s along the path hides a spot for 0.45 s of 2 s. Behind the
    // car its shadow is 5 m long and ends at 5.9 m, and its own echo does not reach there.
    [Fact]
    public async Task TheGroundBehindADrivingCarIsDarkerByTheTimeItIsHidden()
    {
        SarRequest request = OutsideVehicleTests.Request(0, 0, 60) with { PixelSpacingMetres = 0.5, ExposureSeconds = 2 };
        SarImage without = await Render(request, SarImagerTests.Plain);
        SarImage with = await Render(request, SarImagerTests.Plain, Vehicle(1, Car, 0, 0, 0, 10));

        double[] seen = Shares(without, with, p => p.EastMetres is > 2.5 and < 5.3 && Math.Abs(p.NorthMetres) < 5);

        Assert.True(seen.Length > 50);
        Assert.InRange(seen.Average(), 0.765, 0.785);

        // In 16 steps of 1.25 m the car covers a spot three or four times.
        Assert.All(seen, share => Assert.InRange(share, 0.74, 0.82));
        Assert.All(
            Shares(without, with, p => p.EastMetres is < -3 or > 6.7 || Math.Abs(p.NorthMetres) > 25),
            share => Assert.Equal(1, share));
    }

    // A parked lorry is part of the scene, so its shadow comes from the rays. One that hardly moves must have the same one,
    // on the ground and on a wall. Nothing metallic returns an echo here.
    [Theory]
    [InlineData(false, null, 0, 0.01)]
    [InlineData(false, null, 0.01, 0)]
    [InlineData(false, null, 0.007, 0.007)]
    [InlineData(false, 30.0, 0, 0.01)]
    [InlineData(true, null, 0, 0.01)]
    [InlineData(true, 30.0, 0.007, 0.007)]
    public async Task ASlowLorryHasTheShadowOfAParkedOne(bool wall, double? orientation, double east, double north)
    {
        // The radar looks down at 45 degrees from the west. The wall begins 1.75 m or more behind the lorry.
        FixedSceneSource scenes = SarImagerTests.Fixed(
            (_, _) => 0, wall ? [LineTracerTests.Box(10, 15, -40, 40, 30)] : []);
        SarOptions options = SarImagerTests.Plain with
        {
            MaxReflectionMetres = 0,
            Brightness = new Only(material => wall ? !IsGround(material) && material != SurfaceClass.Metal : IsGround(material)),
        };
        SarRequest request = Request(80, orientation) with { ResolutionMetres = 0, ExposureSeconds = 1 };
        Target slow = Vehicle(1, Lorry, east == 0 ? 7 : 0.5, 0, east, north);
        Target parked = slow with { States = [slow.States[0] with { Velocity = new Velocity(0, 0, 0) }] };

        SarImage without = await With();
        SarImage moving = await With(slow);
        SarImage waiting = await With(parked);

        double hidden = Sum(without) - Sum(waiting);
        Assert.True(hidden > 0);
        // Rays lie 0.25 m apart, so an edge can be off by half of that: of 4 m on the ground, of 2.25 m on the wall.
        double tolerance = 0.125 / (wall ? 2.25 : 4);
        Assert.InRange((Sum(without) - Sum(moving)) / hidden, 1 - tolerance, 1 + tolerance);

        // Within one pixel at the edges: where all pixels around one agree in the parked picture, the other one agrees too.
        (int rows, int columns) = (without.Grid.Rows, without.Grid.Columns);
        (int dark, int light) = (0, 0);
        for (int row = 1; row < rows - 1; row++)
        {
            for (int column = 1; column < columns - 1; column++)
            {
                if (Around(waiting, row, column).All(value => value == 0) && Around(without, row, column).All(value => value > 0))
                {
                    dark++;
                    Assert.Equal(0, At(moving, row, column));
                }
                else if (Around(waiting, row, column).SequenceEqual(Around(without, row, column)))
                {
                    light++;
                    Assert.Equal(At(without, row, column), At(moving, row, column));
                }
            }
        }

        Assert.True(wall || dark > 50);
        Assert.True(light > 10_000);

        Task<SarImage> With(params Target[] vehicles) =>
            new SarImager(scenes, options: options, targets: new Vehicles(vehicles)).RenderAsync(request, Token);
        static float At(SarImage image, int row, int column) => image.Intensity.Span[(row * image.Grid.Columns) + column];
        static float[] Around(SarImage image, int row, int column) =>
            [.. from r in Enumerable.Range(row - 1, 3) from c in Enumerable.Range(column - 1, 3) select At(image, r, c)];
    }

    [Fact]
    public async Task TwoVehiclesInFrontOfTheSameSpotHideItOnce()
    {
        SarOptions options = SarImagerTests.Plain with { Brightness = new Only(IsGround) };
        SarRequest request = Request(60);

        SarImage one = await Render(request, options, Vehicle(1, Lorry, 0, 0, 0, 5));
        SarImage two = await Render(request, options, Vehicle(1, Lorry, 0, 0, 0, 5), Vehicle(2, Lorry, 0, 0, 0, 5));

        AssertSamePicture(one, two);
        Assert.NotEmpty(Changed(await Render(request, options), one));
    }

    // At 10 m/s towards the radar the echo lies 1,000 m to the north, and the shadow at the true place.
    [Fact]
    public async Task TheShadowIsAtTheTruePlaceAndTheEchoElsewhere()
    {
        Target car = Vehicle(1, Car, 0, 0, -10, 0);

        (List<LocalPoint> places, bool darker, bool brighter) = await Difference(OutsideVehicleTests.Request(0, 0, 100), car);
        Assert.True(darker && !brighter);
        Assert.All(places, p => Assert.True(p.EastMetres is > -5 and < 10 && Math.Abs(p.NorthMetres) < 3));

        (_, darker, brighter) = await Difference(OutsideVehicleTests.Request(-50, 1000, 100), car);
        Assert.True(brighter && !darker);
    }

    // The image begins 50 m before the middle. The lorry stands 60 m before it with its front to the radar, so it ends at
    // -51.75 m, and its shadow is 13.3 m long.
    [Theory]
    [InlineData(-60, true)]
    [InlineData(-80, false)]
    public async Task AVehicleInFrontOfTheImageThrowsItsShadowIntoIt(double east, bool reaches)
    {
        (List<LocalPoint> places, bool darker, bool brighter) =
            await Difference(OutsideVehicleTests.Request(0, 0, 100), Vehicle(1, Lorry, east, 0, -10, 0));

        Assert.False(brighter);
        Assert.Equal(reaches, darker);
        Assert.All(places, p => Assert.True(p.EastMetres < -36 && Math.Abs(p.NorthMetres) < 3));
    }

    private static async Task<(List<LocalPoint> Places, bool Darker, bool Brighter)> Difference(SarRequest request, Target vehicle)
    {
        // One piece of ground for all requests, so that not even rounding changes a pixel that the vehicle does not touch.
        var scenes = new FixedSceneSource(Scene.Create(new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)), Credits = CreditSet.None,
            Terrain = GroundGrid.Create(new TerrainLayout(-15_000, -15_000, 30_000, 2, 2), [0, 0, 0, 0], new VerticalDatum("test")),
        }));
        SarImage without = await new SarImager(scenes, options: SarImagerTests.Plain).RenderAsync(request, Token);
        SarImage with = await new SarImager(scenes, options: SarImagerTests.Plain, targets: new Vehicles(vehicle))
            .RenderAsync(request, Token);
        double[] shares = Shares(without, with, _ => true);
        Assert.Empty(with.Info.Notices);
        return (Changed(without, with), shares.Any(share => share < 1), shares.Any(share => share > 1));
    }

    private static bool IsGround(SurfaceClass material) => material is SurfaceClass.UnknownGround or SurfaceClass.Soil;

    private static Task<SarImage> Render(SarRequest request, SarOptions options, params Target[] vehicles) =>
        new SarImager(SarImagerTests.Fixed((_, _) => 0, []), options: options, targets: new Vehicles(vehicles))
            .RenderAsync(request with { ResolutionMetres = 0 }, Token);

    // How bright each pixel is with the vehicle, compared with the picture without it.
    private static double[] Shares(SarImage without, SarImage with, Func<LocalPoint, bool> where)
    {
        var frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel));
        var shares = new List<double>();
        for (int i = 0; i < without.Intensity.Length; i++)
        {
            GeoPoint point = without.Grid.ToGeographic(
                new PixelPosition((i / without.Grid.Columns) + 0.5, (i % without.Grid.Columns) + 0.5));
            if (where(frame.ToLocal(new GeoPosition(
                point.LatitudeDegrees, point.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel))))
            {
                shares.Add(with.Intensity.Span[i] / without.Intensity.Span[i]);
            }
        }

        return [.. shares];
    }

    private sealed class Only(Func<SurfaceClass, bool> returns) : IBrightnessProfile
    {
        public string Name => "only some";

        public double EchoPerBeamArea(SurfaceClass material, double cosine) => returns(material) ? 1 : 0;

        public double ReflectedShare(SurfaceClass material) => 0;
    }
}
