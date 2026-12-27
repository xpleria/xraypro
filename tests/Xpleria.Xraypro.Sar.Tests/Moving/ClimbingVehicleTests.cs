using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Moving;
using Xunit;
using static Xpleria.Xraypro.Sar.Tests.Moving.MovingVehicleTests;

namespace Xpleria.Xraypro.Sar.Tests.Moving;

/// <summary>Moving vehicles on slopes: their climb displaces the echo too.</summary>
public sealed class ClimbingVehicleTests
{
    private static readonly TargetSize Small = new(1, 1, 0.2);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The table of the design page, and by the same rule: shift = -(10,000 * east - 3,000 * climb) / 100, and the echo keeps
    // its distance from the radar. A vehicle without a climb would be displaced by 100 times its speed.
    [Theory]
    [InlineData(0.05, 14, 0, -1379)]
    [InlineData(0.05, -14, 0, 1379)]
    [InlineData(0.05, 0, 14, 0)]
    [InlineData(0.1, 20, 0, -1940)]
    [InlineData(0.2, 20, 0, -1910)]
    public async Task OnASlopeTheClimbDisplacesTheEchoToo(double rise, double east, double north, double shift)
    {
        await AssertEchoAt(shift, new Slope { Height = Eastwards(rise) }, Vehicle(1, Small, 0, 0, east, north));
    }

    [Fact]
    public async Task AClimbOfTheSourceIsKept()
    {
        Target vehicle = Vehicle(1, Small, 0, 0, 20, 0);
        TargetState state = vehicle.States[0];

        await AssertEchoAt(
            -1970, new Slope { Height = Eastwards(0.1) },
            vehicle with { States = [state with { Velocity = state.Velocity with { UpMetresPerSecond = 1 } }] });
    }

    [Fact]
    public async Task OnABridgeAVehicleIsTakenToDriveLevel()
    {
        Target vehicle = Vehicle(1, Small, 0, 0, 20, 0);

        await AssertEchoAt(
            -2000, new Slope { Height = Eastwards(0.1) },
            vehicle with { States = [vehicle.States[0] with { RoadLeavesTerrain = true }] });
    }

    // The notice comes only if a vehicle would have got a climb.
    [Fact]
    public async Task ASurfaceModelGivesNoClimbAndTheImageSaysSo()
    {
        var surface = new Slope { Height = Eastwards(0.1), IsSurface = true };
        Target vehicle = Vehicle(1, Small, 0, 0, 20, 0);
        TargetState state = vehicle.States[0];
        Target level = vehicle with { States = [state with { RoadLeavesTerrain = true }] };

        await AssertEchoAt(-2000, surface, vehicle, "sar.climb-unknown");
        await AssertEchoAt(-2000, surface, level);
    }

    // Level, the echo would lie 30 m beside this image, which is 60 m long.
    [Fact]
    public async Task AVehicleFromOutsideCanAppearOnlyBecauseOfItsClimb()
    {
        SarRequest request = OutsideVehicleTests.Request(-190, -1940, 60);
        Target vehicle = Vehicle(1, Small, 0, 0, 20, 0);

        Assert.Equal(0, Sum(await Imager(new Slope(), vehicle).RenderAsync(request, Token)));
        Assert.True(Sum(await Imager(new Slope { Height = Eastwards(0.1) }, vehicle).RenderAsync(request, Token)) > 0);
    }

    // Only 50 vehicles from outside can be drawn. With some climb the first 50 could appear in this image, but on a surface
    // model they have none. The last one appears without a climb.
    [Fact]
    public async Task OnASurfaceModelNoPlaceIsKeptForClimbsThatCannotBe()
    {
        Target[] vehicles =
        [
            .. Enumerable.Range(1, OutsideVehicles.Most).Select(id => Vehicle((ulong)id, Small, 0, 0, 20, 0)),
            Vehicle(100, Small, 0, 60, 20, 0),
        ];

        SarImage image = await Imager(new Slope { IsSurface = true }, vehicles)
            .RenderAsync(OutsideVehicleTests.Request(-190, -1940, 60), Token);

        Assert.True(Sum(image) > 0);
        Assert.Equal(["sar.climb-unknown"], Codes(image));
    }

    // The vehicle drives north and uphill with 2.85 m/s, so its echo lies 85 m ahead of it. The images end at different places
    // south of it: some hold the vehicle and the ground behind it, some only the vehicle, some neither.
    // Without reflections the loaded area ends close to the image.
    [Fact]
    public async Task CloseToTheEdgeOfTheLoadedAreaAVehicleLooksTheSameInEveryImage()
    {
        Target vehicle = Vehicle(1, new TargetSize(4, 2, 1.5), 0, 0, 0, 15);
        Func<double, double, double> height = (_, north) => Math.Clamp(north, -100, 100) * 0.19;
        SarImage whole = await Imager(new Slope { Height = height }, vehicle)
            .RenderAsync(OutsideVehicleTests.Request(0, 0, 60, 600), Token);
        (int inside, int outside) = (0, 0);

        for (int south = -60; south <= 76; south += 4)
        {
            var land = new Slope { Height = height };
            SarImage image = await Imager(land, vehicle).RenderAsync(OutsideVehicleTests.Request(0, south + 80, 60, 160), Token);

            Assert.True(AssertSamePlace(image, whole) > 0, $"no echo at {south}");
            Assert.Empty(image.Info.Notices);
            (inside, outside) = land.Scenes == 1 ? (inside + 1, outside) : (inside, outside + 1);
        }

        Assert.True(inside > 3 && outside > 3, $"inside {inside}, outside {outside}");
    }

    // The climb reads the heights of the ground itself. They must be those on which this module puts the vehicle. A cell is
    // two triangles here, but one bent surface for the climb; the cells of this terrain are plane, so that both are the same.
    [Fact]
    public void TheClimbIsTakenFromTheSameHeightsAsThePlaceOfTheVehicle()
    {
        var layout = new TerrainLayout(-300, -300, 10, 61, 61);
        var builder = new TerrainGridBuilder(layout, new VerticalDatum("test"));
        var random = new Random(5);
        float[] eastwards = [.. Enumerable.Range(0, layout.Columns).Select(_ => random.NextSingle() * 2)];
        float[] northwards = [.. Enumerable.Range(0, layout.Rows).Select(_ => random.NextSingle() * 2)];
        for (int i = 0; i < layout.Columns * layout.Rows; i++)
        {
            builder.Set(i % layout.Columns, i / layout.Columns, eastwards[i % layout.Columns] + northwards[i / layout.Columns]);
        }

        var frame = new LocalFrame(new GeoPosition(47, 9, 0, VerticalReference.MeanSeaLevel));
        var terrain = new TerrainResult(frame, builder.ToGround(), new TerrainOrigin("test", "1", null), CreditSet.None, []);
        for (int i = 0; i < 200; i++)
        {
            (double east, double north) = ((random.NextDouble() * 500) - 250, (random.NextDouble() * 500) - 250);
            double heading = random.NextDouble() * 2 * Math.PI;
            (double toEast, double toNorth) = (Math.Sin(heading), Math.Cos(heading));
            var target = new Target(1, TargetType.Ground, new TargetSize(4, 2, 1.5),
                [new TargetState(At(0), new Velocity(10 * toEast, 10 * toNorth, 0), default, 0)]) { StandsOnGround = true };

            double climb = GroundMotion.VelocityOn(terrain, target, target.States[0]).UpMetresPerSecond;

            Assert.Equal(10 * (Height(GroundMotion.ReachMetres) - Height(-GroundMotion.ReachMetres)) / 30, climb, 1e-4);

            double Height(double ahead) => GroundSearch.HeightAt(terrain, At(ahead).Point);

            GeoPosition At(double ahead) => frame.ToGeographic(new LocalPoint(east + (ahead * toEast), north + (ahead * toNorth), 0));
        }
    }

    private static Func<double, double, double> Eastwards(double rise) => (east, _) => Math.Clamp(east, -100, 100) * rise;

    private static SarImager Imager(Slope land, params Target[] vehicles) =>
        new(land, options: SarImagerTests.Plain with { Brightness = new OnlyMetal(), MaxReflectionMetres = 0 }, targets: new Vehicles(vehicles));

    private static async Task AssertEchoAt(double shift, Slope land, Target vehicle, params string[] notices)
    {
        double nearer = Math.Sqrt((10_000.0 * 10_000) - (shift * shift)) - 10_000;
        SarRequest request = OutsideVehicleTests.Request(nearer, shift, 60);

        SarImage image = await Imager(land, vehicle).RenderAsync(request, Token);
        SarImage without = await Imager(land).RenderAsync(request, Token);

        List<LocalPoint> places = Changed(without, image);
        Assert.NotEmpty(places);

        // One pixel, half a pixel of rounding, and up to 1.2 m because the ground curves, which the rule leaves out.
        Assert.Equal(shift, (places.Min(p => p.NorthMetres) + places.Max(p => p.NorthMetres)) / 2, 2.7);
        Assert.Equal(nearer, (places.Min(p => p.EastMetres) + places.Max(p => p.EastMetres)) / 2, 1.5);
        Assert.Equal(notices, Codes(image));
    }

    /// <summary>Terrain by a function of the place, of which every request gets only the part it asks for.</summary>
    private sealed class Slope : ISceneSource
    {
        private int _scenes;

        public Func<double, double, double> Height { get; init; } = (_, _) => 0;

        public bool IsSurface { get; init; }

        public int Scenes => _scenes;

        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct) => new(new HeightExtent(-20, 20, 20));

        public ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref _scenes);
            const double Spacing = 2;
            GeoBounds area = request.LoadedArea;
            LocalPoint low = Local(area.SouthDegrees, area.WestDegrees), high = Local(area.NorthDegrees, area.EastDegrees);
            (double west, double south) = (Math.Floor(low.EastMetres / Spacing), Math.Floor(low.NorthMetres / Spacing));
            int columns = (int)(Math.Ceiling(high.EastMetres / Spacing) - west) + 1;
            int rows = (int)(Math.Ceiling(high.NorthMetres / Spacing) - south) + 1;
            var builder = new TerrainGridBuilder(
                new TerrainLayout(west * Spacing, south * Spacing, Spacing, columns, rows), new VerticalDatum("test"));
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    builder.Set(column, row, (float)Height((west + column) * Spacing, (south + row) * Spacing));
                }
            }

            return new(Scene.Create(new SceneParts
            {
                Frame = request.Frame, Credits = CreditSet.None, Terrain = IsSurface ? builder.ToSurface() : builder.ToGround(),
            }));

            LocalPoint Local(double latitude, double longitude) =>
                request.Frame.ToLocal(new GeoPosition(latitude, longitude, 0, VerticalReference.MeanSeaLevel));
        }
    }
}
