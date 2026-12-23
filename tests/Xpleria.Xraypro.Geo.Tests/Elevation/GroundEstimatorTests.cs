using System.Collections.Immutable;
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
        Assert.Equal("ground/1", scene.Report.Terrain.Method);
        Assert.Contains(scene.Report.Notices, n => n.Code == "ground.estimated-from-surface");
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

        Assert.Equal(0, estimate.None);
        Assert.True(estimate.Near > 100);
        ElevationGrid grid = estimate.Grid;
        for (int i = 0; i < grid.Heights.Length; i++)
        {
            // Streets keep their height; under and beside houses only the smoothing could leave a trace of a roof.
            Assert.Equal(500, grid.Heights.Span[i], 0.01);
        }
    }

    [Fact]
    public async Task WithoutOpenCellsNearbyTheFixedTilesAreReadAndElseThereIsNoHeight()
    {
        // One roof over 48 x 48 cells in the middle of the tile from 64 to 128 in both directions, counted from the
        // zero of the system: 48 degrees are 172,800 cells, 2,700 tiles; 9 degrees are 32,400, 506 tiles and 16 cells.
        var hall = new Town(400, 400) { Roofs = [(120, 72, 168, 120)] };
        GroundEstimate tile = await Estimate(hall, 143, 95, 145, 97);
        Assert.True(tile.Far > 0);
        Assert.Equal(0, tile.None);
        Assert.All(tile.Grid.Heights.ToArray(), height => Assert.Equal(500, height, 0.01));

        // A roof over more than the tile and its neighbours.
        var city = new Town(600, 600) { Roofs = [(20, 20, 380, 380)] };
        GroundEstimate none = await Estimate(city, 199, 199, 201, 201);
        Assert.True(none.None > 0);
        Assert.All(none.Grid.Heights.ToArray(), height => Assert.True(float.IsNaN(height)));

        var error = await Assert.ThrowsAsync<DataUnavailableException>(async () =>
            await new TerrainBuilder([city], map: city).BuildAsync(Request(city, 195, 195, 205, 205), [], Token));
        Assert.Contains("cannot be estimated", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSameCellHasTheSameBitsForDifferentAreas()
    {
        // Uneven ground, houses, a wood and a hall that needs the fixed tiles.
        var town = new Town(400, 400)
        {
            Ground = (x, y) => 500 + (3 * Math.Sin(x / 7)) + (2 * Math.Cos(y / 5)) + (0.1 * x),
            Woods = [(100.3, 60.2, 111.7, 80.9)],
            Halls = [(120, 72, 168, 120)],
        };
        ElevationGrid wide = (await Estimate(town, 90, 60, 180, 130)).Grid;
        foreach ((int west, int south, int east, int north) in new[] { (95, 65, 105, 75), (130, 80, 160, 118), (165, 100, 180, 130) })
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

            Assert.True(same > 100);
        }
    }

    [Fact]
    public async Task TheSameBitsForAnyNumberOfThreads()
    {
        var town = new Town(200, 200) { Ground = (x, y) => 500 + (3 * Math.Sin(x / 7)) + (0.1 * y) };
        var estimator = new GroundEstimator(town, town);
        GeoBounds area = Bounds(60, 60, 140, 140);
        Assert.Equal(
            (await estimator.EstimateAsync(area, 30, 1, Token)).Grid.Heights.ToArray(),
            (await estimator.EstimateAsync(area, 30, 8, Token)).Grid.Heights.ToArray());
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
        Assert.Equal(policy == SurfaceModelPolicy.EstimateGround ? "ground/1" : null, scene.Report.Terrain.Method);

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
