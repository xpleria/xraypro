using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Scenes;

namespace Xpleria.Xraypro.Geo.Tests.Elevation;

/// <summary>
/// Ground estimated from a made-up surface model in cells of one second of arc. Places are given in cells from the
/// corner (48, 9); whole numbers are the centres of cells.
/// </summary>
public sealed class GroundEstimatorTests
{
    private const double Cell = 1.0 / 3600;
    private const double Roof = 12;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheTownIsTakenOffAndTheHousesStandOnTheEstimate()
    {
        var town = new Town(200, 200);
        SceneRequest request = Request(town, 85, 85, 115, 115);
        var scenes = new GeoSceneSource(town, [town]);
        Scene scene = await scenes.GetSceneAsync(request, Token);

        Assert.IsType<GroundGrid>(scene.Terrain);
        Assert.Equal("ground/2", scene.Report.Terrain.Method);
        Notice notice = Assert.Single(scene.Report.Notices, n => n.Code == "ground.estimated-from-surface");
        Assert.Contains("one place only", notice.Text, StringComparison.Ordinal);
        Assert.Contains("slopes", notice.Text, StringComparison.Ordinal);
        Assert.Contains("With a ground model", notice.Text, StringComparison.Ordinal);
        // The share of the area the source loads, which is wider than the one asked for, so only its range is known here.
        Match share = Regex.Match(notice.Text, @" ([0-9]+(\.[0-9])?) percent of the cells are estimated\. ");
        Assert.True(share.Success, notice.Text);
        Assert.InRange(double.Parse(share.Groups[1].Value, CultureInfo.InvariantCulture), 0.1, 100);
        Assert.Contains(scene.Credits, c => c.SourceId == "map");
        Assert.NotEmpty(scene.Solids);

        // Level ground at 500 m under every house, not the 512 m of the surface.
        Assert.All(scene.Solids, house => Assert.Equal(500, Height(scene, house.Outline[0], house.BaseUpMetres), 0.5));
        HeightExtent extent = await scenes.GetHeightExtentAsync(request, Token);
        Assert.All(Heights(scene), height => Assert.InRange(height, extent.LowestGroundMetres, extent.HighestGroundMetres));
    }

    [Fact]
    public async Task NoCellAtAHouseKeepsTheSurfaceHeight()
    {
        var town = new Town(200, 200);
        GroundEstimate estimate = await Estimate(town, 80, 80, 120, 120);

        Assert.Equal(0, estimate.Far);
        Assert.True(estimate.Near > 100);
        ElevationGrid grid = estimate.Grid;
        for (int i = 0; i < grid.Heights.Length; i++)
        {
            // Streets keep their height; under and beside houses only the smoothing could leave a trace of a roof.
            Assert.Equal(500, grid.Heights.Span[i], 0.01);
        }
    }

    [Fact]
    public async Task FarFromOpenCellsTheSurfaceIsLoweredByWhatTheEstimatesAroundTakeOff()
    {
        // One roof over 48 x 48 cells on a slope; its middle is more than 20 cells from the open ground.
        var hall = new Town(400, 400) { Roofs = [(120, 72, 168, 120)], Ground = (x, y) => 500 + (0.7 * x) + (0.4 * y) };
        GroundEstimate estimate = await Estimate(hall, 143, 95, 145, 97);
        Assert.True(estimate.Far > 0);
        Assert.Equal(0, estimate.Usual);

        // The estimates around take the whole roof off, 12 m; the usual height has a little weight as well.
        Assert.Equal(hall.Ground(144, 96), At(estimate.Grid, 144, 96), 0.2);
    }

    [Fact]
    public async Task DeepInAWoodWithoutAnyEstimateInReachTheUsualHeightIsTakenOff()
    {
        var city = new Town(600, 600) { Roofs = [], Woods = [(20, 20, 380, 380)] };
        GroundEstimate deep = await Estimate(city, 199, 199, 201, 201);
        Assert.Equal((0L, deep.Cells, deep.Cells), (deep.Near, deep.Far, deep.Usual));
        Assert.All(deep.Grid.Heights.ToArray(), height => Assert.Equal(500 + Roof - 2, height, 0.001));

        var scenes = new GeoSceneSource(city, [city]);
        SceneRequest request = Request(city, 195, 195, 205, 205);
        Scene scene = await scenes.GetSceneAsync(request, Token);
        Assert.True((await Estimate(city, 195, 195, 205, 205)).Usual > 0);

        // All of the source in reach is at 512 m, so the extent holds only because it allows for the cover.
        HeightExtent extent = await scenes.GetHeightExtentAsync(request, Token);
        Assert.Equal(500 + Roof - 25, extent.LowestGroundMetres, 0.01);
        Assert.All(Heights(scene), height => Assert.InRange(height, extent.LowestGroundMetres, extent.HighestGroundMetres));
    }

    [Fact]
    public async Task TheGroundUnderALargeWoodHasNoSteps()
    {
        // A wood of 260 x 260 cells, from open ground through the estimates to the cells far inside, over several of the
        // tiles of 64 cells that an earlier rule had steps at. The slope runs along its edge, where the estimates see it.
        var town = new Town(400, 400)
        {
            Ground = (x, y) => 500 + (0.5 * y), Roofs = [], Woods = [(60, 40, 320, 300)],
        };
        GroundEstimate estimate = await Estimate(town, 50, 168, 200, 172);
        Assert.True(estimate.Near > 0 && estimate.Far > 0 && estimate.Usual > 0);
        for (int x = 50; x < 200; x++)
        {
            Assert.InRange(At(estimate.Grid, x + 1, 170) - At(estimate.Grid, x, 170), -0.01, 1);
        }
    }

    [Fact]
    public async Task NoEstimateTakesOffMoreThanTheGreatestCover()
    {
        // A wood on a rock 300 m high. What the estimates at its edge take off is no cover, and they reach the middle.
        var town = new Town(400, 400)
        {
            Ground = (x, y) => x is > 43 and < 245 && y is > 25 and < 167 ? 800 : 500, Roofs = [], Woods = [(44, 26, 244, 166)],
        };
        // Six cells behind the last estimates these count almost alone; the usual height still takes a little part.
        GroundEstimate estimate = await Estimate(town, 143, 49, 145, 51);
        Assert.Equal((0L, 0L), (estimate.Near, estimate.Limited));
        Assert.Equal(800 + Roof - 24.716, At(estimate.Grid, 144, 50), 0.01);

        // Beside the edge the plane of the open cells would lead to 500 m.
        GroundEstimate edge = await Estimate(town, 50, 90, 54, 94);
        Assert.Equal((0L, edge.Cells, edge.Cells), (edge.Far, edge.Near, edge.Limited));
        Assert.All(edge.Grid.Heights.ToArray(), height => Assert.Equal(800 + Roof - 25, height, 0.01));

        // The extent sees only the top of the rock. Without the limit the ground would be far below it.
        var scenes = new GeoSceneSource(town, [town]);
        SceneRequest request = Request(town, 142, 94, 146, 98);
        Scene scene = await scenes.GetSceneAsync(request, Token);
        HeightExtent extent = await scenes.GetHeightExtentAsync(request, Token);
        Assert.Equal(800 + Roof - 25, extent.LowestGroundMetres, 0.01);
        Assert.All(Heights(scene), height => Assert.InRange(height, extent.LowestGroundMetres, extent.HighestGroundMetres));
    }

    // Uneven ground, houses, a wood and a hall whose middle is far from open cells. If even, a hall alone whose western
    // half loses 12 m and whose eastern half 18 m. Its middle cell, (144, 96), sees both with the same weight, because
    // the column through it is shared between the halves.
    private static Town WithAHall(bool even) => even
        ? new Town(400, 400) { Ground = (x, y) => x < 170 && y is > 70 and < 122 && (x > 144 || (x == 144 && y < 96)) ? 506 : 500, Roofs = [], Halls = [(120, 72, 168, 120)] }
        : new Town(400, 400)
        {
            Ground = (x, y) => 500 + (3 * Math.Sin(x / 7)) + (2 * Math.Cos(y / 5)) + (0.1 * x),
            Woods = [(100.3, 60.2, 111.7, 80.9)],
            Halls = [(120, 72, 168, 120)],
        };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSameCellHasTheSameBitsForDifferentAreas(bool even)
    {
        Town town = WithAHall(even);
        GroundEstimate whole = await Estimate(town, 90, 60, 180, 130);
        Assert.True(whole.Far > 0);
        ElevationGrid wide = whole.Grid;
        foreach ((int west, int south, int east, int north) in new[] { (95, 65, 105, 75), (130, 80, 160, 118), (143, 95, 145, 97), (165, 100, 180, 130) })
        {
            ElevationGrid part = (await Estimate(town, west, south, east, north)).Grid;
            int dx = (int)Math.Round((part.WestX - wide.WestX) / Cell), dy = (int)Math.Round((part.SouthY - wide.SouthY) / Cell);
            int same = 0;
            for (int row = 0; row < part.Rows; row++)
            {
                for (int column = 0; column < part.Columns; column++)
                {
                    if ((uint)(column + dx) < (uint)wide.Columns && (uint)(row + dy) < (uint)wide.Rows)
                    {
                        Assert.Equal(
                            BitConverter.SingleToInt32Bits(wide.At(column + dx, row + dy)),
                            BitConverter.SingleToInt32Bits(part.At(column, row)));
                        same++;
                    }
                }
            }

            Assert.True(same > 8);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSameBitsForAnyNumberOfThreads(bool even)
    {
        Town town = WithAHall(even);
        var estimator = new GroundEstimator(town, town);
        GeoBounds area = Bounds(100, 60, 180, 130);
        GroundEstimate one = await estimator.EstimateAsync(area, 30, 1, Token);
        Assert.True(one.Far > 0);
        foreach (int threads in new[] { 2, 3, 8, -1 })
        {
            GroundEstimate more = await estimator.EstimateAsync(area, 30, threads, Token);
            Assert.Equal(one.Grid.Heights.ToArray(), more.Grid.Heights.ToArray());
            Assert.Equal((one.Near, one.Far, one.Usual, one.Limited), (more.Near, more.Far, more.Usual, more.Limited));
        }
    }

    [Fact]
    public async Task ALakeBesideAHouseDoesNotPullTheGroundDown()
    {
        // Water 20 m below the land, up to the row of cells beside the house.
        var town = new Town(200, 200)
        {
            Ground = (x, y) => x < 98 ? 480 : 500,
            Roofs = [(100, 95, 103, 105)],
            Lakes = [(60, 60, 97.5, 140)],
        };
        ElevationGrid grid = (await Estimate(town, 99, 96, 104, 104)).Grid;
        for (int x = 99; x <= 104; x++)
        {
            Assert.Equal(500, At(grid, x, 100), 0.01);
        }
    }

    [Fact]
    public async Task TheEstimateNeverRisesAboveTheSurface()
    {
        // A wood fills a hollow, so all open ground around it is higher.
        var town = new Town(200, 200)
        {
            Ground = (x, y) => Math.Abs(x - 100) < 6 && Math.Abs(y - 100) < 6 ? 470 : 500,
            Roofs = [],
            Woods = [(94, 94, 106, 106)],
        };
        ElevationGrid grid = (await Estimate(town, 90, 90, 110, 110)).Grid;
        Assert.Equal(470 + Roof, At(grid, 100, 100), 0.01);
    }

    [Fact]
    public async Task TheEstimateFollowsAnEvenSlopeUnderBuildings()
    {
        // About 8 percent. The plain percentile would be several metres too low.
        var town = new Town(200, 200) { Ground = (x, y) => 500 + (1.5 * x) + (0.8 * y), Roofs = [(99, 99, 101, 101)] };
        ElevationGrid grid = (await Estimate(town, 90, 90, 110, 110)).Grid;
        for (int y = 90; y <= 110; y++)
        {
            for (int x = 90; x <= 110; x++)
            {
                Assert.Equal(town.Ground(x, y), At(grid, x, y), 0.01);
            }
        }
    }

    [Theory]
    [InlineData(0, 1.5)]
    [InlineData(1.5, 0)]
    public async Task BesideAStraightBlockTheEstimateFollowsTheSlopeAlongItOnly(double east, double north)
    {
        // From x = 97 the search sees the open columns 92 and 93 and nothing beyond the block.
        var town = new Town(200, 200) { Ground = (x, y) => 500 + (east * x) + (north * y), Roofs = [(95, 60, 105, 140)] };
        ElevationGrid grid = (await Estimate(town, 90, 95, 110, 105)).Grid;
        if (east == 0)
        {
            for (int x = 90; x <= 110; x++)
            {
                Assert.Equal(town.Ground(x, 100), At(grid, x, 100), 0.01);
            }
        }
        else
        {
            // A known limit: across the line there is no slope, so the height is that of the lower column.
            Assert.Equal(town.Ground(92, 100), At(grid, 97, 100), 0.01);
        }
    }

    [Fact]
    public async Task AFlatShoreDoesNotPullDownTheStripBesideIt()
    {
        // Water, a cell half in it, one open cell, a row of houses, and a slope behind them.
        var town = new Town(200, 200)
        {
            Ground = (x, y) => x < 98 ? 480 : x == 98 ? 485 : 500 + (2 * (x - 99)),
            Roofs = [(101, 60, 103, 140)],
            Lakes = [(60, 60, 97.6, 140)],
        };
        ElevationGrid grid = (await Estimate(town, 99, 95, 106, 105)).Grid;
        for (int x = 99; x <= 106; x++)
        {
            Assert.Equal(town.Ground(x, 100), At(grid, x, 100), 0.01);
        }
    }

    [Fact]
    public async Task IfAllOpenCellsNearbyTouchWaterTheEstimatesAroundAreUsed()
    {
        // A canal through a wood; the only cells without trees are those at the canal.
        var town = new Town(200, 200)
        {
            Ground = (x, y) => x is 100 or 101 && y is >= 60 and <= 140 ? 480 : 500,
            Roofs = [],
            Woods = [(60, 60, 98.2, 140), (102.8, 60, 140, 140)],
            Lakes = [(99.6, 60, 100.7, 140)],
        };
        GroundEstimate estimate = await Estimate(town, 103, 98, 107, 102);
        Assert.True(estimate.Far > 0);
        Assert.Equal(0, estimate.Near);

        // The usual height, 7 m less than the trees, has a little weight here.
        Assert.InRange(At(estimate.Grid, 105, 100), 499.99, 501);

        Scene scene = await new GeoSceneSource(town, [town]).GetSceneAsync(Request(town, 103, 98, 107, 102), Token);
        Assert.All(Heights(scene), height => Assert.InRange(height, 479.99, 501));
    }

    [Fact]
    public async Task OpenCellsAlmostOnOneLineGiveNoWildPlane()
    {
        // Between the woods only the column 100 is open, and beside it two cells that fall steeply towards the east.
        // A plane through them would lead to the lowest of them, 480 m.
        var town = new Town(200, 200)
        {
            Ground = (x, y) => y == 100 && x is 101 or 102 ? 500 - (10 * (x - 100)) : 500,
            Roofs = [],
            Woods = [(60, 60, 98.2, 140), (101.8, 101.8, 140, 140), (101.8, 60, 140, 98.2), (103.8, 98.4, 140, 101.6)],
        };
        ElevationGrid grid = (await Estimate(town, 104, 99, 106, 101)).Grid;
        Assert.Equal(500, At(grid, 105, 100), 0.01);
    }

    [Fact]
    public async Task FarOutsideTheOpenCellsTheHeightStaysWithinThePromisedRange()
    {
        // A clearing of 7 x 7 cells in a wood, 60 m higher in the west than in the east. Its plane would lead to
        // 400 m in the east and far above the trees in the west.
        var town = new Town(200, 200)
        {
            Ground = (x, y) => x is >= 95 and <= 103 && y is >= 95 and <= 103 ? 500 + (10 * Math.Clamp(102 - x, 0, 6)) : 500,
            Roofs = [],
            Woods = [(60, 60, 94.2, 140), (103.8, 60, 140, 140), (94, 60, 104, 94.2), (94, 103.8, 104, 140)],
        };
        ElevationGrid grid = (await Estimate(town, 80, 90, 120, 110)).Grid;
        Assert.Equal(500, At(grid, 112, 99), 0.01);
        Assert.Equal(500 + Roof, At(grid, 86, 99), 0.01);

        var scenes = new GeoSceneSource(town, [town]);
        foreach ((int west, int east) in new[] { (108, 116), (82, 90) })
        {
            SceneRequest request = Request(town, west, 95, east, 103);
            Scene scene = await scenes.GetSceneAsync(request, Token);
            HeightExtent extent = await scenes.GetHeightExtentAsync(request, Token);
            Assert.All(Heights(scene), height => Assert.InRange(height, extent.LowestGroundMetres, extent.HighestGroundMetres));
        }
    }

    [Fact]
    public async Task ACoarseAnswerIsTheMeanOfWholeBlocks()
    {
        var town = new Town(200, 200) { Ground = (x, y) => 500 + (0.5 * x) };
        ElevationGrid fine = (await Estimate(town, 80, 80, 120, 120)).Grid;
        GroundEstimate coarse = await new GroundEstimator(town, town).EstimateAsync(Bounds(90, 90, 110, 110), 95, -1, Token);
        Assert.Equal(3 * Cell, coarse.Grid.SpacingX, 1e-9);
        int x = (int)Math.Round(((coarse.Grid.WestX - 9) / Cell) + 6), y = (int)Math.Round(((coarse.Grid.SouthY - 48) / Cell) + 6);
        double mean = Enumerable.Range(0, 9).Average(i => (double)At(fine, x - 1 + (i % 3), y - 1 + (i / 3)));
        Assert.Equal(mean, coarse.Grid.At(2, 2), 0.001);
    }

    [Theory]
    [InlineData(SurfaceModelPolicy.Refuse)]
    [InlineData(SurfaceModelPolicy.UseWithoutObjects)]
    [InlineData(SurfaceModelPolicy.EstimateGround)]
    public async Task ThePolicyDecides(SurfaceModelPolicy policy)
    {
        var town = new Town(200, 200);
        var scenes = new GeoSceneSource(town, [town], policy);
        SceneRequest request = Request(town, 90, 90, 110, 110);
        if (policy == SurfaceModelPolicy.Refuse)
        {
            await Assert.ThrowsAsync<DataUnavailableException>(async () => await scenes.GetSceneAsync(request, Token));
            await Assert.ThrowsAsync<DataUnavailableException>(async () => await scenes.GetHeightExtentAsync(request, Token));
            return;
        }

        Scene scene = await scenes.GetSceneAsync(request, Token);
        Assert.Equal(policy == SurfaceModelPolicy.EstimateGround, scene.Solids.Length > 0);
        Assert.Equal(policy == SurfaceModelPolicy.EstimateGround ? "ground/2" : null, scene.Report.Terrain.Method);

        // The terrain a scene names can be asked for again, and only it.
        SceneRequest again = Request(town, 90, 90, 110, 110, scene.Report.Terrain);
        TerrainResult terrain = await scenes.GetTerrainAsync(again, Token);
        Assert.Equal(scene.Terrain.Heights.ToArray(), terrain.Terrain.Heights.ToArray());
        SceneRequest other = Request(town, 90, 90, 110, 110, scene.Report.Terrain with { Method = "other/1" });
        await Assert.ThrowsAsync<DataUnavailableException>(async () => await scenes.GetTerrainAsync(other, Token));
    }

    private static ValueTask<GroundEstimate> Estimate(Town town, double west, double south, double east, double north) =>
        new GroundEstimator(town, town).EstimateAsync(Bounds(west, south, east, north), 30, -1, Token);

    private static float At(ElevationGrid grid, int x, int y) => grid.At(
        (int)Math.Round((9 + (x * Cell) - grid.WestX) / Cell), (int)Math.Round((48 + (y * Cell) - grid.SouthY) / Cell));

    private static GeoPoint Place(double x, double y) => new(48 + (y * Cell), 9 + (x * Cell));

    private static GeoBounds Bounds(double west, double south, double east, double north) =>
        GeoBounds.From([Place(west, south), Place(east, north)]);

    private static MapPolygon Box((double West, double South, double East, double North) box) => new()
    {
        Outer = [Place(box.West, box.South), Place(box.East, box.South), Place(box.East, box.North), Place(box.West, box.North)],
    };

    private static SceneRequest Request(Town town, double west, double south, double east, double north, TerrainOrigin? terrain = null)
    {
        GeoPoint middle = Place((west + east) / 2, (south + north) / 2);
        return new SceneRequest
        {
            Frame = new LocalFrame(new GeoPosition(
                middle.LatitudeDegrees, middle.LongitudeDegrees, town.Ground(100, 100), VerticalReference.MeanSeaLevel)),
            RequestedArea = SceneFootprint.FromQuad(new GeoQuad(
                Place(west, south), Place(east, south), Place(east, north), Place(west, north))),
            LoadedArea = Bounds(west, south, east, north),
            SmallestDetailMetres = 30,
            Time = DateTimeOffset.UnixEpoch,
            RequiredTerrain = terrain,
        };
    }

    private static double Height(Scene scene, PlanePoint at, double up) =>
        scene.Frame.ToGeographic(new LocalPoint(at.EastMetres, at.NorthMetres, up)).HeightMetres;

    private static IEnumerable<double> Heights(Scene scene)
    {
        TerrainLayout layout = scene.Terrain.Layout;
        for (int i = 0; i < scene.Terrain.Heights.Length; i++)
        {
            yield return Height(
                scene,
                new PlanePoint(
                    (float)(layout.WestMetres + (i % layout.Columns * layout.SpacingMetres)),
                    (float)(layout.SouthMetres + (i / layout.Columns * layout.SpacingMetres))),
                scene.Terrain.Heights.Span[i]);
        }
    }

    /// <summary>The map and the surface model of one made-up place, with houses in every fifth cell if nothing else is said.</summary>
    private sealed class Town(int columns, int rows) : IElevationSource, IMapSource
    {
        private ImmutableArray<(double West, double South, double East, double North)>? _roofs;

        public Func<double, double, double> Ground { get; init; } = (_, _) => 500;

        public ImmutableArray<(double West, double South, double East, double North)> Roofs
        {
            get => _roofs ??=
            [
                .. from x in Enumerable.Range(0, columns / 5) from y in Enumerable.Range(0, rows / 5)
                   select ((x * 5) + 0.7, (y * 5) + 0.7, (x * 5) + 1.4, (y * 5) + 1.3),
            ];
            init => _roofs = value;
        }

        public ImmutableArray<(double West, double South, double East, double North)> Halls { get; init; } = [];

        public ImmutableArray<(double West, double South, double East, double North)> Woods { get; init; } = [];

        public ImmutableArray<(double West, double South, double East, double North)> Lakes { get; init; } = [];

        ElevationDescriptor IElevationSource.Descriptor { get; } = new(
            Source("surface"), ElevationKind.Surface, ElevationCrs.Wgs84, 30, new VerticalDatum("test"), null);

        SourceDescriptor IMapSource.Descriptor { get; } = Source("map");

        private static SourceDescriptor Source(string id) => new(new DataCredit
        {
            SourceId = id,
            AttributionText = "Test data",
            LicenceName = "test",
            LicenceUrl = new Uri("https://example.org/licence"),
            DatasetUrl = new Uri("https://example.org/data"),
            DatasetVersion = "1",
            Duties = LicenceDuties.Attribution,
        });

        // A cell has the height of the roof if any roof touches it, more than a real one would.
        private float Surface(long x, long y)
        {
            bool high = Roofs.Concat(Halls).Concat(Woods).Any(box =>
                x + 0.5 >= box.West && x - 0.5 <= box.East && y + 0.5 >= box.South && y - 0.5 <= box.North);
            return (float)(Ground(x, y) + (high ? Roof : 0));
        }

        public ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct)
        {
            // Whole blocks of cells, counted from the zero of the system.
            int block = Math.Max(1, (int)(spacingMetres / 30.8));
            long west = (long)Math.Floor(bounds.WestDegrees / Cell / block) - 1, south = (long)Math.Floor(bounds.SouthDegrees / Cell / block) - 1;
            int width = (int)(Math.Ceiling(bounds.EastDegrees / Cell / block) - west) + 2;
            int height = (int)(Math.Ceiling(bounds.NorthDegrees / Cell / block) - south) + 2;
            var heights = new float[width * height];
            Parallel.For(0, heights.Length, i =>
            {
                double sum = 0;
                for (int k = 0; k < block * block; k++)
                {
                    sum += Surface(((west + (i % width)) * block) + (k % block) - 32_400, ((south + (i / width)) * block) + (k / block) - 172_800);
                }

                heights[i] = (float)(sum / (block * block));
            });
            double offset = (block - 1) / 2.0;
            return ValueTask.FromResult(new ElevationGrid(
                ((IElevationSource)this).Descriptor, ((west * block) + offset) * Cell, ((south * block) + offset) * Cell,
                block * Cell, block * Cell, width, height, heights));
        }

        public ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct)
        {
            // Only what touches the bounds, as a real map answers.
            IEnumerable<(FeatureId Id, MapPolygon Area)> Near(
                string kind, MapLayers layer, ImmutableArray<(double West, double South, double East, double North)> boxes) =>
                (layers & layer) == 0 ? [] : boxes.Select((box, i) => (new FeatureId($"map:{kind}/{i}"), Box(box))).Where(item =>
                {
                    GeoBounds own = GeoBounds.From(item.Item2.Outer);
                    return own.WestDegrees <= bounds.EastDegrees && own.EastDegrees >= bounds.WestDegrees
                        && own.SouthDegrees <= bounds.NorthDegrees && own.NorthDegrees >= bounds.SouthDegrees;
                });

            return ValueTask.FromResult(new MapData
            {
                Buildings =
                [
                    .. Near("house", MapLayers.Buildings, Roofs).Concat(Near("hall", MapLayers.Buildings, Halls))
                        .Select(b => new MapBuilding { Id = b.Id, Area = b.Area, HeightMetres = Roof }),
                ],
                Areas =
                [
                    .. Near("wood", MapLayers.LandCover, Woods).Select(a => new MapArea
                    {
                        Id = a.Id, Area = a.Area, Kind = MapAreaKind.LandCover, Class = SurfaceClass.Tree,
                    }),
                ],
                Water = [.. Near("lake", MapLayers.Water, Lakes).Select(w => new WaterBody(w.Id, WaterKind.Standing, w.Area.Outer))],
                Credits = new CreditSet([((IMapSource)this).Descriptor.Credit]),
            });
        }
    }
}
