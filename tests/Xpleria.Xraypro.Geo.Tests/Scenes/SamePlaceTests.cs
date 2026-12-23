using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Scenes;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.World.Props;
using static Xpleria.Xraypro.Geo.Tests.Scenes.MadePlace;

namespace Xpleria.Xraypro.Geo.Tests.Scenes;

// What two requests see of one place: next to each other, from another side, with other margins, with other data.
public sealed class SamePlaceTests
{
    private const double TowerHeight = 40;

    // The lake reaches beyond every image here.
    private const double LakeSouth = 285, LakeNorth = 320;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A tower in the south; in the north, across east 0, a house, a wood, a car park and a lake.
    private static MapData Place() => new()
    {
        Buildings =
        [
            Building("osm:way/tower", TowerHeight, Box(-5, -5, 5, 5)),
            Building("osm:way/house", 9, Box(-15, 140, 15, 155)),
        ],
        Areas =
        [
            new MapArea
            {
                Id = new FeatureId("osm:way/wood"), Kind = MapAreaKind.LandCover, Class = SurfaceClass.Tree,
                Area = new MapPolygon { Outer = Box(-60, 170, 60, 230) },
            },
            new MapArea
            {
                Id = new FeatureId("osm:way/park"), Kind = MapAreaKind.Parking, Class = SurfaceClass.Asphalt,
                Area = new MapPolygon { Outer = Box(-60, 240, 60, 270) },
            },
        ],
        Water = [new WaterBody(new FeatureId("osm:way/lake"), WaterKind.Standing, Box(-400, LakeSouth, 400, LakeNorth))],
    };

    // Rising to the east; on the lake uneven, so that a level found from a part of it would be another.
    private static double Height(double east, double north) =>
        north is > LakeSouth and < LakeNorth ? 395 + (0.002 * east) + (0.3 * Math.Sin(east / 7)) : 400 + (0.01 * east);

    private static (SarImager Imager, Kept Scenes) Imager()
    {
        var map = new MadeMap("map", Place());
        var scenes = new Kept(new GeoSceneSource(map, [new Ground(Credit("ground"), Height)], props: new PropSource(7, map)));
        return (new SarImager(scenes), scenes);
    }

    private static async Task<SarImage> Image(SarImager imager, GeoPoint centre, double size, PlatformState radar)
    {
        Resolved<SarArea> area = await imager.ResolveAsync(
            new SarInputs { CentrePoint = centre, SwathWidthMetres = size, AlongTrackLengthMetres = size }, radar, Token);
        return await imager.RenderAsync(new SarRequest { Area = area.Value, PixelSpacingMetres = 1 }, Token);
    }

    private static double Level(Scene scene, PlanePoint at, double up) =>
        scene.Frame.ToGeographic(new LocalPoint(at.EastMetres, at.NorthMetres, up)).HeightMetres;

    private static GeoPoint OnGround(Scene scene, PlanePoint at, double up) =>
        scene.Frame.ToGeographic(new LocalPoint(at.EastMetres, at.NorthMetres, up)).Point;

    // Height above the sea of the corner of the terrain nearest to a place.
    private static double Terrain(Scene scene, GeoPoint place)
    {
        LocalPoint at = scene.Frame.ToLocal(new GeoPosition(
            place.LatitudeDegrees, place.LongitudeDegrees, 395, VerticalReference.MeanSeaLevel));
        TerrainLayout layout = scene.Terrain.Layout;
        int column = (int)Math.Round((at.EastMetres - layout.WestMetres) / layout.SpacingMetres);
        int row = (int)Math.Round((at.NorthMetres - layout.SouthMetres) / layout.SpacingMetres);
        return Level(
            scene,
            new PlanePoint(
                (float)(layout.WestMetres + (column * layout.SpacingMetres)),
                (float)(layout.SouthMetres + (row * layout.SpacingMetres))),
            scene.Terrain.Heights.Span[(row * layout.Columns) + column]);
    }

    private static void SameContent((SceneRequest Request, Scene Scene) a, (SceneRequest Request, Scene Scene) b)
    {
        Solid first = Assert.Single(a.Scene.Solids, s => s.Id == new FeatureId("osm:way/house"));
        Solid second = Assert.Single(b.Scene.Solids, s => s.Id == new FeatureId("osm:way/house"));
        Assert.Equal(first.Outline.Length, second.Outline.Length);
        Assert.All(first.Outline, corner => Assert.Contains(second.Outline, other => Geodesy.Between(
            OnGround(a.Scene, corner, first.BaseUpMetres), OnGround(b.Scene, other, second.BaseUpMetres)).DistanceMetres < 0.01));

        // The lowest ground under the house and its height, both above the sea.
        Assert.Equal(
            Level(a.Scene, first.Outline[0], first.BaseUpMetres), Level(b.Scene, second.Outline[0], second.BaseUpMetres), 0.01);
        Assert.Equal(first.TopUpMetres.Value - first.BaseUpMetres, second.TopUpMetres.Value - second.BaseUpMetres, 0.001);

        Prop[] here = [.. a.Scene.Props.Where(p => b.Request.LoadedArea.Contains(p.Position)).OrderBy(Order)];
        Prop[] there = [.. b.Scene.Props.Where(p => a.Request.LoadedArea.Contains(p.Position)).OrderBy(Order)];
        Assert.Contains(here, p => p.Kind == PropKind.Tree);
        Assert.Contains(here, p => p.Kind == PropKind.Car);

        // The same to the last bit, but for the ground under them: each scene has a grid of its own.
        Assert.Equal(here.Select(p => p with { BaseHeightMetres = null }), there.Select(p => p with { BaseHeightMetres = null }));
        Assert.All(here.Zip(there), pair => Assert.Equal(
            pair.First.BaseHeightMetres!.Value, pair.Second.BaseHeightMetres!.Value, 0.01));

        // Away from the shore, where corners are neither land nor half land.
        double level = Terrain(a.Scene, At(0, 302));
        Assert.InRange(level, 393, 397);
        foreach (int east in new[] { -20, -10, 0, 10, 20 })
        {
            Assert.Equal(level, Terrain(a.Scene, At(east, 302)), 0.005);
            Assert.Equal(level, Terrain(b.Scene, At(east, 302)), 0.005);
        }

        static (double, double) Order(Prop prop) => (prop.Position.LatitudeDegrees, prop.Position.LongitudeDegrees);
    }

    [Fact]
    public async Task TwoAdjoiningImagesWithoutASeriesShowTheSameObjectsAndTheSameLakeLevelAcrossTheirEdge()
    {
        (SarImager imager, Kept scenes) = Imager();
        await Image(imager, At(-100, 230), 200, Radar(270));
        await Image(imager, At(100, 230), 200, Radar(270));

        Assert.Equal(2, scenes.Scenes.Count);
        Assert.NotEqual(scenes.Scenes[0].Scene.Frame.Origin, scenes.Scenes[1].Scene.Frame.Origin);
        SameContent(scenes.Scenes[0], scenes.Scenes[1]);
    }

    [Fact]
    public async Task FromAnotherSideThePlaceIsTheSameAndTheShadowIsTurnedByTheCalculatedAngle()
    {
        (SarImager imager, Kept scenes) = Imager();
        PlatformState west = Radar(270), northwest = Radar(310);
        double first = ShadowDirection(await Image(imager, At(0, 100), 500, west));
        double second = ShadowDirection(await Image(imager, At(0, 100), 500, northwest));

        SameContent(scenes.Scenes[0], scenes.Scenes[1]);

        // Away from the point below each radar, as calculated at the tower.
        double from = Away(west), to = Away(northwest);
        Assert.InRange(Math.Abs(Math.IEEERemainder(to - from, 360)), 39, 41);
        Assert.InRange(Math.Abs(Math.IEEERemainder(first - from, 360)), 0, 1);
        Assert.InRange(Math.Abs(Math.IEEERemainder(second - to, 360)), 0, 1);
        Assert.InRange(Math.Abs(Math.IEEERemainder(second - first - (to - from), 360)), 0, 1);

        static double Away(PlatformState radar) =>
            Geodesy.Between(At(0, 0), radar.Position.Point).StartAzimuthDegrees + 180;
    }

    // From the tower to the middle of its shadow. Nothing else casts a shadow this far south.
    private static double ShadowDirection(SarImage image)
    {
        double east = 0, north = 0;
        int count = 0;
        ReadOnlySpan<byte> mask = image.Mask.Span;
        for (int row = 0; row < image.Grid.Rows; row++)
        {
            for (int column = 0; column < image.Grid.Columns; column++)
            {
                if (mask[(row * image.Grid.Columns) + column] != (byte)SarPixelState.Shadow)
                {
                    continue;
                }

                (double x, double y) = Metres(image.Grid.ToGeographic(new PixelPosition(row, column)));
                if (y < 15 && (x * x) + (y * y) < 170 * 170)
                {
                    (east, north, count) = (east + x, north + y, count + 1);
                }
            }
        }

        // 10 m wide and 40 m * 10 km / 2.6 km long.
        Assert.InRange(count, 1_000, 2_600);
        return double.RadiansToDegrees(Math.Atan2(east, north));
    }

    [Fact]
    public async Task MissingLandInTheMarginIsFilledTheSameThroughTwoAreas()
    {
        // Hills, and nothing beyond a coast from north-west to south-east. The land nearest to a place beyond it
        // lies south-west of that place, for some places outside the second area but not outside the first.
        var source = new GeoSceneSource(new MadeMap("map", new MapData()), [new Ground(
            Credit("ground"), (x, y) => x + y > 500 ? double.NaN : 400 + (0.1 * x) + (5 * Math.Sin(y / 20)))]);
        var frame = new LocalFrame(new GeoPosition(48, 9, 400, VerticalReference.MeanSeaLevel));

        TerrainResult first = await Ask(Box(100, 100, 240, 240), Box(100, 100, 450, 250));
        TerrainResult second = await Ask(Box(130, 195, 230, 245), Box(120, 190, 420, 330));
        Assert.Contains(first.Notices, n => n.Code == "terrain.margin-filled");
        Assert.Contains(second.Notices, n => n.Code == "terrain.margin-filled");

        TerrainLayout a = first.Terrain.Layout, b = second.Terrain.Layout;
        Assert.Equal(a.SpacingMetres, b.SpacingMetres);
        var filled = new List<float>();
        for (int row = 0; row < a.Rows; row++)
        {
            for (int column = 0; column < a.Columns; column++)
            {
                double east = a.WestMetres + (column * a.SpacingMetres), north = a.SouthMetres + (row * a.SpacingMetres);
                int otherColumn = (int)Math.Round((east - b.WestMetres) / b.SpacingMetres);
                int otherRow = (int)Math.Round((north - b.SouthMetres) / b.SpacingMetres);
                if (east + north < 510 || otherColumn < 0 || otherColumn >= b.Columns || otherRow < 0 || otherRow >= b.Rows)
                {
                    continue;
                }

                float height = first.Terrain.Heights.Span[(row * a.Columns) + column];
                Assert.Equal(height, second.Terrain.Heights.Span[(otherRow * b.Columns) + otherColumn]);
                filled.Add(height);
            }
        }

        Assert.True(filled.Count > 100, $"corners {filled.Count}");
        Assert.DoesNotContain(filled, float.IsNaN);
        Assert.True(filled.Max() - filled.Min() > 1, "the fill is level, so any two would agree");

        async Task<TerrainResult> Ask(IReadOnlyList<GeoPoint> requested, IReadOnlyList<GeoPoint> loaded) =>
            await source.GetTerrainAsync(
                new SceneRequest
                {
                    Frame = frame,
                    RequestedArea = SceneFootprint.FromQuad(new GeoQuad(requested[0], requested[1], requested[2], requested[3])),
                    LoadedArea = GeoBounds.From(loaded),
                    SmallestDetailMetres = 4,
                    Time = Noon,
                },
                Token);
    }

    [Fact]
    public async Task AnAreaResolvedOnAnOlderEditionOfTheTerrainIsRefusedThoughAnotherSourceCovers()
    {
        SarArea area = (await Edition("1").ResolveAsync(
            new SarInputs { CentrePoint = At(0, 0), SwathWidthMetres = 100, AlongTrackLengthMetres = 100 }, Radar(270), Token)).Value;
        Assert.Equal("first", area.Series.Scene.Terrain!.SourceId);
        var request = new SarRequest { Area = area, PixelSpacingMetres = 2 };

        DataUnavailableException refused = await Assert.ThrowsAsync<DataUnavailableException>(
            () => Edition("2").RenderAsync(request, Token));
        Assert.Equal("first", refused.SourceId);

        // The same edition is taken, and the second source would do for a new area.
        await Edition("1").RenderAsync(request, Token);
        SarArea other = (await new SarImager(new GeoSceneSource(new MadeMap("map", new MapData()), [Second()])).ResolveAsync(
            new SarInputs { CentrePoint = At(0, 0), SwathWidthMetres = 100, AlongTrackLengthMetres = 100 }, Radar(270), Token)).Value;
        Assert.Equal("second", other.Series.Scene.Terrain!.SourceId);

        static Ground Second() => new(Credit("second"), (_, _) => 400);
        static SarImager Edition(string version) => new(new GeoSceneSource(
            new MadeMap("map", new MapData()), [new Ground(Credit("first", version), (_, _) => 400), Second()]));
    }
}
