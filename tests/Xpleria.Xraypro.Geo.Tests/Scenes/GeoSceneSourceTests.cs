using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Scenes;

namespace Xpleria.Xraypro.Geo.Tests.Scenes;

// A small made-up place near 48 N, 9 E. One step of the positions below is 0.0001 degrees.
public sealed class GeoSceneSourceTests
{
    private const double Step = 0.0001;

    private static GeoPoint At(double east, double north) => new(48 + (north * Step), 9 + (east * Step));

    private static ImmutableArray<GeoPoint> Box(double west, double south, double east, double north) =>
        [At(west, south), At(east, south), At(east, north), At(west, north)];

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

    // Answers with cells of 0.00005 degrees that lie on the same lattice for every request.
    private sealed class Ground(Func<double, double, double> height) : IElevationSource
    {
        private const double Cell = 0.00005;

        public ElevationDescriptor Descriptor { get; } = new(
            Source("ground"), ElevationKind.Ground, ElevationCrs.Wgs84, 4, new VerticalDatum("test"), null);

        public ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct)
        {
            long west = (long)Math.Floor(bounds.WestDegrees / Cell) - 1, south = (long)Math.Floor(bounds.SouthDegrees / Cell) - 1;
            int columns = (int)(Math.Ceiling(bounds.EastDegrees / Cell) - west) + 2;
            int rows = (int)(Math.Ceiling(bounds.NorthDegrees / Cell) - south) + 2;
            var heights = new float[columns * rows];
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    double x = (west + column + 0.5) * Cell, y = (south + row + 0.5) * Cell;
                    heights[(row * columns) + column] = (float)height((x - 9) / Step, (y - 48) / Step);
                }
            }

            return ValueTask.FromResult(new ElevationGrid(
                Descriptor, (west + 0.5) * Cell, (south + 0.5) * Cell, Cell, Cell, columns, rows, heights));
        }
    }

    private sealed class Map(MapData data) : IMapSource
    {
        public SourceDescriptor Descriptor { get; } = Source("map");

        public ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct)
        {
            bool Has(MapLayers layer) => (layers & layer) != 0;
            return ValueTask.FromResult(new MapData
            {
                Buildings = Has(MapLayers.Buildings) ? data.Buildings : [],
                Ways = Has(MapLayers.Roads) ? data.Ways : [],
                Water = Has(MapLayers.Water) ? data.Water : [],
                Points = Has(MapLayers.WindPower) ? data.Points : [],
                Credits = new CreditSet([Descriptor.Credit]),
            });
        }
    }

    private static SceneRequest Request() => new()
    {
        Frame = new LocalFrame(new GeoPosition(48.001, 9.001, 0, VerticalReference.MeanSeaLevel)),
        RequestedArea = SceneFootprint.FromQuad(new GeoQuad(At(2, 2), At(18, 2), At(18, 18), At(2, 18))),
        LoadedArea = new GeoBounds(48, 9, 48.002, 9.002),
        SmallestDetailMetres = 4,
        Time = DateTimeOffset.UnixEpoch,
    };

    private static MapBuilding House(double west, double south, double east, double north) => new()
    {
        Id = new FeatureId("osm:way/1"),
        Area = new MapPolygon { Outer = Box(west, south, east, north) },
        Type = "house",
        HeightMetres = 9,
    };

    [Fact]
    public async Task AHouseStandsOnTheLowestGroundUnderItAndTheHeightsHoldTheScene()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        // The ground rises eastwards by half a metre in each step, from 500 m at step 0.
        var source = new GeoSceneSource(
            new Map(new MapData { Buildings = [House(8, 8, 10, 9)] }), [new Ground((x, y) => 500 + (0.5 * x))]);

        Scene scene = await source.GetSceneAsync(Request(), ct);
        HeightExtent extent = await source.GetHeightExtentAsync(Request(), ct);

        Solid house = Assert.Single(scene.Solids);
        // The west wall is at step 8: 504 m, 10 cm of curvature aside.
        Assert.Equal(504, house.BaseUpMetres, 0.1);
        Assert.Equal(house.BaseUpMetres + 9, house.TopUpMetres.Value, 0.001);
        Assert.Equal(1, scene.Report.BuildingHeights.Tagged);
        Assert.Contains(scene.Credits, credit => credit.SourceId == "map");
        Assert.InRange(504 + 9, extent.LowestGroundMetres, extent.HighestTopMetres);
        Assert.True(extent.LowestGroundMetres <= 500);
        Assert.True(extent.HighestGroundMetres >= 510);
        Assert.True(extent.HighestTopMetres >= 519);

        // No height of the scene lies outside the extent: every corner of the ground and the whole house.
        double Level(double east, double north, double up) =>
            scene.Frame.ToGeographic(new LocalPoint(east, north, up)).HeightMetres;
        TerrainLayout layout = scene.Terrain.Layout;
        for (int row = 0; row < layout.Rows; row++)
        {
            for (int column = 0; column < layout.Columns; column++)
            {
                double height = Level(
                    layout.WestMetres + (column * layout.SpacingMetres), layout.SouthMetres + (row * layout.SpacingMetres),
                    scene.Terrain.Heights.Span[(row * layout.Columns) + column]);
                Assert.InRange(height, extent.LowestGroundMetres, extent.HighestGroundMetres);
            }
        }

        foreach (PlanePoint corner in house.Outline)
        {
            Assert.InRange(
                Level(corner.EastMetres, corner.NorthMetres, house.TopUpMetres.Value),
                extent.LowestGroundMetres, extent.HighestTopMetres);
        }
    }

    [Fact]
    public async Task ACourtyardDoesNotSetTheBaseOfItsHouse()
    {
        // A pit to 490 m in the middle of the courtyard; the walls stand on 500 m.
        MapBuilding block = House(4, 4, 16, 16);
        var withYard = new MapBuilding
        {
            Id = block.Id,
            Type = block.Type,
            HeightMetres = block.HeightMetres,
            Area = new MapPolygon { Outer = block.Area.Outer, Holes = [Box(7, 7, 13, 13)] },
        };
        var source = new GeoSceneSource(
            new Map(new MapData { Buildings = [withYard] }),
            [new Ground((x, y) => x is > 9 and < 11 && y is > 9 and < 11 ? 490 : 500)]);

        Scene scene = await source.GetSceneAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal(500, Assert.Single(scene.Solids).BaseUpMetres, 0.1);
    }

    [Fact]
    public async Task APondAcrossTheNotchOfALakeKeepsItsOwnLevel()
    {
        // The lake is a U; all corners of the pond lie in its arms, the pond itself crosses the notch.
        ImmutableArray<GeoPoint> u =
            [At(2, 2), At(18, 2), At(18, 18), At(13, 18), At(13, 6), At(7, 6), At(7, 18), At(2, 18)];
        var data = new MapData
        {
            Water =
            [
                new WaterBody(new FeatureId("osm:relation/1"), WaterKind.Standing, u),
                new WaterBody(new FeatureId("osm:relation/2"), WaterKind.Standing, Box(4, 10, 16, 14)),
            ],
        };
        var source = new GeoSceneSource(new Map(data), [new Ground((x, y) => y < 4 ? 98 : 101)]);

        TerrainResult terrain = await source.GetTerrainAsync(Request(), TestContext.Current.CancellationToken);

        TerrainLayout layout = terrain.Terrain.Layout;
        GeoPoint place = At(10, 12);
        LocalPoint local = terrain.Frame.ToLocal(
            new GeoPosition(place.LatitudeDegrees, place.LongitudeDegrees, 101, VerticalReference.MeanSeaLevel));
        int column = (int)Math.Round((local.EastMetres - layout.WestMetres) / layout.SpacingMetres);
        int row = (int)Math.Round((local.NorthMetres - layout.SouthMetres) / layout.SpacingMetres);
        Assert.Equal(101, terrain.Terrain.Heights.Span[(row * layout.Columns) + column], 0.01);
    }

    [Fact]
    public async Task ALakeInsideALakeTakesTheLevelOfTheOuterOne()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        // The inner lake shares the eastern shore, where the land is at 101 m. On the western shore
        // of the outer lake it is at 98 m, so the outer level is 98 m and the inner one alone would be 101 m.
        var data = new MapData
        {
            Water =
            [
                new WaterBody(new FeatureId("osm:relation/1"), WaterKind.Standing, Box(4, 4, 16, 16)),
                new WaterBody(new FeatureId("osm:relation/2"), WaterKind.Standing, Box(12, 4, 16, 16)),
            ],
        };
        var source = new GeoSceneSource(new Map(data), [new Ground((x, y) => x < 4 ? 98 : 101)]);

        TerrainResult terrain = await source.GetTerrainAsync(Request(), ct);

        TerrainLayout layout = terrain.Terrain.Layout;
        foreach (double east in new[] { 8.0, 14.0 })
        {
            GeoPoint place = At(east, 10);
            LocalPoint local = terrain.Frame.ToLocal(
                new GeoPosition(place.LatitudeDegrees, place.LongitudeDegrees, 98, VerticalReference.MeanSeaLevel));
            int column = (int)Math.Round((local.EastMetres - layout.WestMetres) / layout.SpacingMetres);
            int row = (int)Math.Round((local.NorthMetres - layout.SouthMetres) / layout.SpacingMetres);
            Assert.Equal(98, terrain.Terrain.Heights.Span[(row * layout.Columns) + column], 0.01);
        }
    }

    [Fact]
    public async Task ATurbineStandsOnTheGroundWithItsStartSizes()
    {
        var data = new MapData
        {
            Points = [new MapPoint { Id = new FeatureId("osm:node/1"), Kind = MapPointKind.WindTurbine, Position = At(10, 10) }],
        };
        var source = new GeoSceneSource(new Map(data), [new Ground((x, y) => 300)]);

        Scene scene = await source.GetSceneAsync(Request(), TestContext.Current.CancellationToken);

        Prop turbine = Assert.Single(scene.Props);
        Assert.Equal(140, turbine.HeightMetres);
        Assert.Equal(300, turbine.BaseHeightMetres!.Value, 0.1);
        Assert.Equal(ValueOrigin.Estimated, turbine.SizeOrigin);
    }
}
