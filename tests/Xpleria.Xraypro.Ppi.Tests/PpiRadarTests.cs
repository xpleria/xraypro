using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Ppi.Tests;

// Made-up scenes around a radar at 48 N, 9 E. Expected values come from geometry, not from the code.
public sealed class PpiRadarTests
{
    private const double PerDecibel = 1022 / 40.0;

    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly VerticalDatum Datum = new("test");

    private static PlatformState Radar(double height, double? region = null) =>
        new(new GeoPosition(48, 9, height, VerticalReference.MeanSeaLevel), null, null, Noon) { RegionRadiusMetres = region };

    private static Scene Place(
        double reach, double spacing, Func<double, double, double>? height = null,
        Action<SceneParts>? add = null)
    {
        int count = (int)Math.Round(2 * reach / spacing) + 1;
        var heights = new float[count * count];
        for (int i = 0; height is not null && i < heights.Length; i++)
        {
            heights[i] = (float)height(-reach + (i % count * spacing), -reach + (i / count * spacing));
        }

        var parts = new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(48, 9, 0, VerticalReference.MeanSeaLevel)),
            Terrain = GroundGrid.Create(new TerrainLayout(-reach, -reach, spacing, count, count), heights, Datum),
            Credits = CreditSet.None,
        };
        add?.Invoke(parts);
        return Scene.Create(parts);
    }

    private static ImmutableArray<PlanePoint> Box(float west, float south, float east, float north) =>
        [new(west, south), new(east, south), new(east, north), new(west, north)];

    private static Sourced<T> From<T>(T value) => new(value, ValueOrigin.Estimated, "height/1", "test", null);

    // 100 m high and 10 m deep, across the view to the east.
    private static void Wall(SceneParts parts) => parts.Solids.Add(new Solid
    {
        Id = new FeatureId("wall"),
        Outline = Box(1_000, -500, 1_010, 500),
        Holes = [],
        BaseUpMetres = 0,
        TopUpMetres = From(100f),
        Roof = From(RoofShape.Flat),
        RoofHeightMetres = From(0f),
    });

    private static ValueTask<SpokeSet> Ask(
        ISceneSource scenes, double height, double maximum, double length, double opening = 2, double beam = 2,
        double? region = null, double steps = 2, PpiOptions? options = null) =>
        new PpiRadar(scenes, null, options) { StepsPerCell = steps }.ScanAsync(
            new PpiRequest
            {
                Radar = Radar(height, region),
                Scan = PpiRequest.TallBeam(90, opening, beam, 0, maximum),
                BlockLengthMetres = length,
            },
            TestContext.Current.CancellationToken);

    private static ValueTask<SpokeSet> Ask(
        Scene scene, double height, double maximum, double length, double opening = 2, double beam = 2,
        double? region = null, double steps = 2) =>
        Ask(new FixedSceneSource(scene), height, maximum, length, opening, beam, region, steps);

    private static double Expected(double echo) => 1 + (1022 * (1 + (Math.Log10(echo) / 4)));

    // A region of 100 km from 10 km up ends at a slant range of 100,576 m; on a flat Earth it would be 100,499 m.
    [Fact]
    public async Task TheRangeEndsAtTheRegionsEdge()
    {
        ValueTask<SpokeSet> From(double nearest) => new PpiRadar(new FixedSceneSource(Place(102_000, 2_000))).ScanAsync(
            new PpiRequest
            {
                Radar = Radar(10_000, 100_000),
                Scan = PpiRequest.TallBeam(90, 2, 2, nearest, 110_000),
                BlockLengthMetres = 10,
            },
            TestContext.Current.CancellationToken);
        Assert.InRange((await From(100_520)).Spokes[0].Blocks.Length, 5, 6);
        await Assert.ThrowsAsync<InvalidRequestException>(async () => await From(100_585));
    }

    [Fact]
    public async Task FlatGroundIsAsBrightAsTheSineOfTheAngle()
    {
        // Between the ends of a block, so that rounding does not decide where the ground begins.
        SpokeSet set = await Ask(Place(4_000, 20), 1_010, 3_500, 50, opening: 40, beam: 5);

        Assert.Equal(SpokeQuantity.EchoIntensity, set.Quantity);
        Assert.Equal(8, set.Spokes.Length);
        foreach (Spoke spoke in set.Spokes)
        {
            Assert.Null(spoke.States);
            Assert.Equal(70, spoke.Blocks.Length);
            for (int i = 0; i < spoke.Blocks.Length; i++)
            {
                double range = 50 * (i + 0.5);
                if (range < 1_000)
                {
                    Assert.Equal(0, spoke.Blocks.Span[i]);
                }
                else if (range > 1_100)
                {
                    // Ground of an unknown kind has the strength 0.1; the sine is height over range.
                    double expected = Expected(0.1 * 1_010 / range);
                    Assert.InRange(spoke.Blocks.Span[i], expected - 3, expected + 3);
                }
            }
        }
    }

    [Theory]
    [InlineData(3_005)]
    [InlineData(3_010)]
    [InlineData(3_015)]
    public async Task AShortLastBlockIsAsBrightAsItsNeighbour(double maximum)
    {
        // Steps of 25 m, which end beyond the range; the last of the blocks of 50 m has only 5 to 15 m.
        ushort[] blocks = (await Ask(Place(4_000, 100), 1_010, maximum, 50)).Spokes[0].Blocks.ToArray();

        Assert.Equal(61, blocks.Length);
        double last = Expected(0.1 * 1_010 / ((3_000 + maximum) / 2));
        Assert.InRange(blocks[60], last - 3, last + 3);
        double before = Expected(0.1 * 1_010 / 2_975);
        Assert.InRange(blocks[59], before - 3, before + 3);
    }

    [Fact]
    public async Task BehindAWallIsNoEcho()
    {
        ushort[] with = (await Ask(Place(3_000, 10, add: Wall), 300, 2_500, 10)).Spokes[0].Blocks.ToArray();
        SpokeSet open = await Ask(Place(3_000, 10), 300, 2_500, 10);
        ushort[] without = open.Spokes[0].Blocks.ToArray();

        // The wall's front spans the slant ranges 1,020 to 1,044 m, and hides the ground up to 1,515 m: 1,544 m slant.
        for (int i = 0; i < with.Length; i++)
        {
            double range = 10 * (i + 0.5);
            if (range is > 1_080 and < 1_500)
            {
                Assert.Equal(0, with[i]);
                Assert.True(without[i] > 0);
            }
            else if (range is < 960 or > 1_600)
            {
                Assert.InRange(with[i], without[i] - 3, without[i] + 3);
            }
        }

        Assert.True(with[103] > without[103] + (6 * PerDecibel), $"wall {with[103]}, ground {without[103]}");
        Assert.Null(open.Spokes[0].States);
    }

    // The ground straight below is 200 m away, beyond the range. A ridge 80 m to the east and 150 m high is not: its
    // edge lies at the root of 80^2 + 50^2, 94.3 m.
    [Fact]
    public async Task ARidgeWithinTheRangeIsSeenWhereTheGroundIsBeyondIt()
    {
        static void Ridge(SceneParts parts) => parts.Solids.Add(new Solid
        {
            Id = new FeatureId("ridge"),
            Outline = Box(80, -200, 90, 200),
            Holes = [],
            BaseUpMetres = 0,
            TopUpMetres = From(150f),
            Roof = From(RoofShape.Flat),
            RoofHeightMetres = From(0f),
        });

        ushort[] with = (await Ask(Place(500, 5, add: Ridge), 200, 150, 10)).Spokes[0].Blocks.ToArray();
        ushort[] without = (await Ask(Place(500, 5), 200, 150, 10)).Spokes[0].Blocks.ToArray();

        Assert.All(with[..9], value => Assert.Equal(0, value));
        Assert.All(with[9..], value => Assert.True(value > 0));
        Assert.All(without, value => Assert.Equal(0, value));
    }

    [Fact]
    public async Task ATownOnFlatGroundHidesWhatLiesBehindIt()
    {
        static void Town(SceneParts parts) => parts.Surfaces.Add(new SurfacePatch
        {
            Class = SurfaceClass.BuiltUp,
            Outline = Box(900, -300, 1_200, 300),
            OutlineOrigin = ValueOrigin.Tagged,
            MeanObjectHeightMetres = 5,
        });

        ushort[] with = (await Ask(Place(3_000, 30, add: Town), 50, 2_400, 30)).Spokes[0].Blocks.ToArray();
        ushort[] without = (await Ask(Place(3_000, 30), 50, 2_400, 30)).Spokes[0].Blocks.ToArray();

        // From 1,200 m the line over the last roof meets the ground at 1,333 m.
        Assert.Equal([0, 0], with[41..43]);
        Assert.DoesNotContain((ushort)0, without[41..43]);
        Assert.True(with[35] > without[35], "a town is brighter than open ground");
        Assert.InRange(with[50], without[50] - 3, without[50] + 3);
    }

    [Fact]
    public async Task TheStepLengthDoesNotChangeTheBrightness()
    {
        Scene waves = Place(3_500, 20, (east, north) => 10 * Math.Sin(east / 80) * Math.Cos(north / 110));
        ushort[] coarse = (await Ask(waves, 1_000, 3_000, 50, steps: 2)).Spokes[0].Blocks.ToArray();
        ushort[] fine = (await Ask(waves, 1_000, 3_000, 50, steps: 16)).Spokes[0].Blocks.ToArray();

        // The block with the point below the radar holds only a sliver of ground.
        for (int i = 22; i < coarse.Length; i++)
        {
            Assert.InRange(coarse[i], fine[i] - (0.25 * PerDecibel), fine[i] + (0.25 * PerDecibel));
        }

        Scene wall = Place(3_000, 10, add: Wall);
        double few = Sum(await Ask(wall, 300, 2_500, 10, steps: 2));
        double many = Sum(await Ask(wall, 300, 2_500, 10, steps: 16));
        Assert.InRange(few / many, 0.97, 1.03);

        static double Sum(SpokeSet set) => set.Spokes[0].Blocks.ToArray()
            .Where(value => value > 0).Sum(value => Math.Pow(10, ((value - 1) / 1022.0 * 4) - 4));
    }

    [Fact]
    public async Task TheHorizonLiesWhereAnEarthRadiusOfFourThirdsPutsIt()
    {
        // Level ground in a flat frame falls by d^2 / 2R. From 100 m the horizon is at 41.2 km, without refraction 35.7.
        Scene earth = Place(
            46_000, 200, (east, north) => -((east * east) + (north * north)) / (2 * 6_371_000.0));
        ushort[] blocks = (await Ask(earth, 100, 45_000, 500)).Spokes[0].Blocks.ToArray();

        Assert.All(blocks[2..79], value => Assert.True(value > 0));
        Assert.All(blocks[85..], value => Assert.Equal(0, value));
    }

    [Theory]
    [InlineData(500, BlockState.OutsideCoverage)] // 51 % of the length, but 26 % of the area.
    [InlineData(750, BlockState.Valid)] // 57 % of the area.
    public async Task APartlyValidBlockIsJudgedByItsArea(double region, BlockState state)
    {
        Spoke spoke = (await Ask(Place(2_000, 20), 100, 1_000, 1_000, region: region)).Spokes[0];

        Assert.Equal(state, spoke.States?.Span[0] ?? BlockState.Valid);
        Assert.Equal(state == BlockState.Valid, spoke.Blocks.Span[0] > 0);
    }

    [Fact]
    public async Task BeyondTheTerrainIsOutsideTheCoverage()
    {
        Spoke spoke = (await Ask(Place(1_000, 20), 100, 2_000, 100)).Spokes[0];

        Assert.Equal(BlockState.Valid, spoke.States!.Value.Span[8]);
        Assert.Equal(BlockState.OutsideCoverage, spoke.States.Value.Span[12]);
        Assert.Equal(0, spoke.Blocks.Span[12]);
    }

    [Fact]
    public async Task TooManyBlocksAreRefusedBeforeASceneIsLoaded()
    {
        var scenes = new Asked(Place(100, 10));
        RequestTooLargeException error = await Assert.ThrowsAsync<RequestTooLargeException>(async () =>
            await Ask(scenes, 1_000, 100_000, 1, opening: 360, beam: 1));

        // 360 spokes share 10 million blocks: 27,777 each.
        Assert.Equal(4, error.FittingBlockLengthMetres);
        Assert.NotNull(error.FittingBeamWidthDegrees);
        await Assert.ThrowsAsync<RequestTooLargeException>(async () =>
            await Ask(scenes, 1_000, 10_000, 1_000, opening: 360, beam: 0.05));
        Assert.Null(scenes.Request);
    }

    [Theory]
    [InlineData(29, SurfaceModelPolicy.EstimateGround, SceneObjects.Single)]
    [InlineData(30, SurfaceModelPolicy.UseWithoutObjects, SceneObjects.AsAreas)]
    public async Task AWidePictureAsksForThePlainSurfaceModelAndForAreas(
        double length, SurfaceModelPolicy policy, SceneObjects objects)
    {
        var scenes = new Asked(Place(2_000, 20));
        await Ask(scenes, 500, 1_500, length);

        Assert.Equal(policy, scenes.Request!.SurfacePolicy);
        Assert.Equal(objects, scenes.Request.Objects);
        Assert.Equal(length, scenes.Request.SmallestDetailMetres);
    }

    [Fact]
    public async Task TheSameRequestGivesTheSamePicture()
    {
        Scene scene = Place(3_000, 10, (east, north) => 20 * Math.Sin(east / 90) * Math.Cos(north / 70), Wall);
        SpokeSet first = await Ask(scene, 300, 2_500, 10, opening: 360, beam: 3);
        SpokeSet again = await Ask(scene, 300, 2_500, 10, opening: 360, beam: 3);

        Assert.Equal(120, first.Spokes.Length);
        foreach ((Spoke one, Spoke other) in first.Spokes.Zip(again.Spokes))
        {
            Assert.True(one.Blocks.Span.SequenceEqual(other.Blocks.Span));
        }

        Assert.Equal(["ppi/1"], first.Info.Profiles);
    }

    [Fact]
    public async Task ARadarInTheGroundIsRefused()
    {
        await Assert.ThrowsAsync<InvalidRequestException>(async () =>
            await Ask(Place(1_000, 20, (_, _) => 200), 100, 500, 50));
    }

    // Keeps the request it was asked with.
    private sealed class Asked(Scene scene) : ISceneSource
    {
        private readonly FixedSceneSource _inner = new(scene);

        public SceneRequest? Request { get; private set; }

        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct) =>
            throw new InvalidOperationException("A PPI scan needs the objects too.");

        public ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
        {
            Request = request;
            return _inner.GetSceneAsync(request, ct);
        }

        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct) =>
            _inner.GetHeightExtentAsync(request, ct);
    }
}
