using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Scenes;

namespace Xpleria.Xraypro.Geo.Tests.Scenes;

// Single objects or areas, at a small made-up place near 48 N, 9 E. One step is 0.0001 degrees.
public sealed class SceneObjectsTests
{
    private const double Step = 0.0001;

    private static readonly SourceDescriptor Made = new(new DataCredit
    {
        SourceId = "made",
        AttributionText = "Test data",
        LicenceName = "test",
        LicenceUrl = new Uri("https://example.org/licence"),
        DatasetUrl = new Uri("https://example.org/data"),
        DatasetVersion = "1",
        Duties = LicenceDuties.Attribution,
    });

    private static GeoPoint At(double east, double north) => new(48 + (north * Step), 9 + (east * Step));

    private static MapPolygon Box(double west, double south, double east, double north) =>
        new() { Outer = [At(west, south), At(east, south), At(east, north), At(west, north)] };

    private static MapData Town() => new()
    {
        // The second house reaches out of the loaded area.
        Buildings =
        [
            new MapBuilding { Id = new FeatureId("osm:way/1"), Area = Box(8, 8, 10, 9), Type = "house", HeightMetres = 9 },
            new MapBuilding { Id = new FeatureId("osm:way/2"), Area = Box(19, 12, 40, 14), Type = "house", HeightMetres = 9 },
        ],
        Ways =
        [
            new MapWay { Id = new FeatureId("osm:way/3"), Kind = MapWayKind.Road, Class = "residential", Line = [At(0, 11), At(20, 11)] },
        ],
        Areas =
        [
            new MapArea { Id = new FeatureId("osm:way/4"), Area = Box(9, 9, 10, 10), Kind = MapAreaKind.LandCover, Class = SurfaceClass.Vegetation },
            new MapArea { Id = new FeatureId("osm:way/5"), Area = Box(5, 5, 15, 15), Kind = MapAreaKind.LandCover, Class = SurfaceClass.BuiltUp },
        ],
        Water = [new WaterBody(new FeatureId("osm:way/6"), WaterKind.Standing, Box(2, 2, 4, 4).Outer, [])],
    };

    // Notes every layer it is asked for. One that ignores the layers returns buildings to a caller that did not ask.
    private sealed class Map(MapData data, bool always = false) : IMapSource
    {
        public MapLayers Asked { get; private set; }

        public SourceDescriptor Descriptor => Made;

        public ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct)
        {
            Asked |= layers;
            bool Has(MapLayers layer) => (layers & layer) != 0;
            return ValueTask.FromResult(new MapData
            {
                Buildings = Has(MapLayers.Buildings) || (always && layers != MapLayers.Water) ? data.Buildings : [],
                Ways = Has(MapLayers.Roads) ? data.Ways : [],
                Areas = Has(MapLayers.LandCover) ? data.Areas : [],
                Water = Has(MapLayers.Water) ? data.Water : [],
                Credits = new CreditSet([Descriptor.Credit]),
            });
        }
    }

    private sealed class Slope(ElevationKind kind) : IElevationSource
    {
        private const double Cell = 0.00005;

        public ElevationDescriptor Descriptor { get; } =
            new(Made, kind, ElevationCrs.Wgs84, 4, new VerticalDatum("test"), null);

        public ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct)
        {
            long west = (long)Math.Floor(bounds.WestDegrees / Cell) - 1, south = (long)Math.Floor(bounds.SouthDegrees / Cell) - 1;
            int columns = (int)(Math.Ceiling(bounds.EastDegrees / Cell) - west) + 2;
            int rows = (int)(Math.Ceiling(bounds.NorthDegrees / Cell) - south) + 2;
            var heights = new float[columns * rows];
            for (int i = 0; i < heights.Length; i++)
            {
                double x = (((west + (i % columns) + 0.5) * Cell) - 9) / Step, y = (((south + (i / columns) + 0.5) * Cell) - 48) / Step;
                heights[i] = (float)(500 + (0.5 * x) + (0.2 * y));
            }

            return ValueTask.FromResult(new ElevationGrid(
                Descriptor, (west + 0.5) * Cell, (south + 0.5) * Cell, Cell, Cell, columns, rows, heights));
        }
    }

    private static SceneRequest Request(
        SceneObjects objects = SceneObjects.Single, SurfaceModelPolicy policy = SurfaceModelPolicy.UseWithoutObjects) => new()
    {
        Frame = new LocalFrame(new GeoPosition(48.001, 9.001, 0, VerticalReference.MeanSeaLevel)),
        RequestedArea = SceneFootprint.FromQuad(new GeoQuad(At(2, 2), At(18, 2), At(18, 18), At(2, 18))),
        LoadedArea = new GeoBounds(48, 9, 48.002, 9.002),
        SmallestDetailMetres = 4,
        Time = DateTimeOffset.UnixEpoch,
        SurfacePolicy = policy,
        Objects = objects,
    };

    private static ValueTask<Scene> SceneAsync(Map map, ElevationKind kind, SceneRequest request) =>
        new GeoSceneSource(map, [new Slope(kind)]).GetSceneAsync(request, TestContext.Current.CancellationToken);

    private static void Same(Scene a, Scene b)
    {
        Assert.Equal(a.Terrain.Layout, b.Terrain.Layout);
        Assert.True(MemoryMarshal.AsBytes(a.Terrain.Heights.Span).SequenceEqual(MemoryMarshal.AsBytes(b.Terrain.Heights.Span)));
        Assert.Equal(a.Solids.Length, b.Solids.Length);
        Assert.Equal(a.Surfaces.Length, b.Surfaces.Length);
        foreach ((SurfacePatch one, SurfacePatch other) in a.Surfaces.Zip(b.Surfaces))
        {
            Assert.Equal((one.Id, one.Class, one.MeanObjectHeightMetres), (other.Id, other.Class, other.MeanObjectHeightMetres));
            Assert.True(one.Outline.AsSpan().SequenceEqual(other.Outline.AsSpan()));
        }

        Assert.Equal(a.Report.Notices, b.Report.Notices);
        Assert.Equal(a.Credits, b.Credits);
    }

    [Fact]
    public async Task APlainSurfaceModelAsksForNoBuildingAndGivesTheSameScene()
    {
        var map = new Map(Town());
        Scene without = await SceneAsync(map, ElevationKind.Surface, Request());
        Scene with = await SceneAsync(new Map(Town(), always: true), ElevationKind.Surface, Request());

        Assert.Equal(MapLayers.None, map.Asked & MapLayers.Buildings);
        Assert.Equal(MapLayers.Roads, map.Asked & MapLayers.Roads);
        Assert.IsType<SurfaceGrid>(without.Terrain);
        Assert.Contains(without.Surfaces, patch => patch.Class == SurfaceClass.Asphalt);
        Same(with, without);
    }

    [Fact]
    public async Task AGroundModelKeepsItsBuildingsUnderEveryPolicy()
    {
        Scene plain = await SceneAsync(new Map(Town()), ElevationKind.Ground, Request());
        Scene estimate = await SceneAsync(new Map(Town()), ElevationKind.Ground, Request(policy: SurfaceModelPolicy.EstimateGround));

        Assert.Equal(2, plain.Solids.Length);
        Assert.DoesNotContain(plain.Surfaces, patch => patch.Class == SurfaceClass.BuiltUp);
        Same(estimate, plain);
    }

    [Theory]
    [InlineData(ElevationKind.Ground)]
    [InlineData(ElevationKind.Surface)]
    public async Task AsAreasATownIsOnePatchAndNoBuildingRoadOrBridgeIsAskedFor(ElevationKind kind)
    {
        var map = new Map(Town());
        Scene scene = await SceneAsync(map, kind, Request(SceneObjects.AsAreas));
        HeightExtent extent = await new GeoSceneSource(map, [new Slope(kind)])
            .GetHeightExtentAsync(Request(SceneObjects.AsAreas), TestContext.Current.CancellationToken);

        Assert.Equal(MapLayers.None, map.Asked & (MapLayers.Buildings | MapLayers.Roads | MapLayers.Bridges | MapLayers.Trees));
        Assert.Empty(scene.Solids);
        Assert.Empty(scene.Bridges);

        // The town lies below the park in it, and the pond is still there.
        Assert.Equal(
            [SurfaceClass.BuiltUp, SurfaceClass.Vegetation, SurfaceClass.Water], scene.Surfaces.Select(patch => patch.Class));
        Assert.Equal(kind == ElevationKind.Ground ? 5f : (float?)null, scene.Surfaces[0].MeanObjectHeightMetres);
        Notice notice = Assert.Single(scene.Report.Notices, n => n.Code == "scene.objects-as-areas");
        Assert.Contains("bridges", notice.Text, StringComparison.Ordinal);
        Assert.Equal(kind == ElevationKind.Ground, notice.Text.Contains("assumed height of 5 m", StringComparison.Ordinal));
        Assert.True(extent.HighestTopMetres >= extent.HighestGroundMetres + 5);
    }

    [Fact]
    public async Task AnUnknownSettingIsRefused()
    {
        await Assert.ThrowsAsync<InvalidRequestException>(
            async () => await SceneAsync(new Map(Town()), ElevationKind.Ground, Request((SceneObjects)3)));
    }
}
