using System.Collections.Immutable;
using OsmSharp;
using OsmSharp.Tags;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Rules;
using Xpleria.Xraypro.Geo.Scenes;

namespace Xpleria.Xraypro.Geo.Tests.Scenes;

// Positions are in steps of 0.0001 degrees from 48 N, 9 E. A step is about 11 m north and 7.5 m east.
public sealed class MapReviewTests
{
    private const double Step = 0.0001;

    private static GeoPoint At(double east, double north) => new(48 + (north * Step), 9 + (east * Step));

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

    // Answers like the real source: by layer, and only what reaches the box that was asked for.
    private sealed class Map(params object[] features) : IMapSource
    {
        public SourceDescriptor Descriptor { get; } = Source("map");

        public ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct)
        {
            bool Has(MapLayers layer) => (layers & layer) != 0;
            bool Near(IEnumerable<GeoPoint> points)
            {
                GeoBounds own = GeoBounds.From([.. points]);
                return own.SouthDegrees <= bounds.NorthDegrees && own.NorthDegrees >= bounds.SouthDegrees
                    && own.WestDegrees <= bounds.EastDegrees && own.EastDegrees >= bounds.WestDegrees;
            }

            return ValueTask.FromResult(new MapData
            {
                Ways = [.. features.OfType<MapWay>().Where(w => (w.Kind == MapWayKind.Waterway
                    ? Has(MapLayers.Water) : Has(MapLayers.Roads | MapLayers.Bridges)) && Near(w.Line))],
                BridgeOutlines = Has(MapLayers.Bridges)
                    ? [.. features.OfType<MapBridgeOutline>().Where(o => Near(o.Area.Outer))] : [],
                Credits = new CreditSet([Descriptor.Credit]),
            });
        }
    }

    private static MapWay Road(int id, int layer, params GeoPoint[] line) => new()
    {
        Id = new FeatureId($"osm:way/{id}"),
        Kind = MapWayKind.Road,
        Class = "residential",
        Line = [.. line],
        WidthMetres = 6,
        Bridge = layer > 0,
        Layer = layer,
    };

    private static SceneRequest Request(double north = 20, double east = 20) => new()
    {
        Frame = new LocalFrame(new GeoPosition(48.001, 9.001, 0, VerticalReference.MeanSeaLevel)),
        RequestedArea = SceneFootprint.FromQuad(new GeoQuad(At(2, 2), At(18, 2), At(18, 18), At(2, 18))),
        LoadedArea = new GeoBounds(48, 9, 48 + (north * Step), 9 + (east * Step)),
        SmallestDetailMetres = 4,
        Time = DateTimeOffset.UnixEpoch,
    };

    private static async Task<Scene> SceneOf(Map map, Func<double, double, double> ground, SceneRequest request) =>
        await new GeoSceneSource(map, [new Ground(ground)]).GetSceneAsync(request, TestContext.Current.CancellationToken);

    private static double Top(Scene scene, int way) => Assert
        .Single(scene.Bridges, b => b.Id!.Value.Value == $"osm:way/{way}")
        .Sections.Value.Max(s => s.UpMetres);

    [Fact]
    public async Task AWideSceneWithoutMapDataSaysSo()
    {
        var centre = new GeoPoint(48.1, 9.15);
        var request = new SceneRequest
        {
            Frame = new LocalFrame(new GeoPosition(48.1, 9.15, 0, VerticalReference.MeanSeaLevel)),
            RequestedArea = SceneFootprint.FromSector(centre, new Sector(0, 360, -3, 6, 0, 10_000), 10_000),
            LoadedArea = new GeoBounds(48.005, 9.01, 48.195, 9.29),
            SmallestDetailMetres = 100,
            Time = DateTimeOffset.UnixEpoch,
            Objects = SceneObjects.AsAreas,
        };

        Scene scene = await SceneOf(new Map(), (_, _) => 400, request);

        Assert.Equal(
            "At least 100 % of the area has no map data; it is treated as open land.",
            Assert.Single(scene.Report.Notices, n => n.Code == "map.no-data").Text);
    }

    [Fact]
    public async Task ALowerBridgeThatContinuesOutsideTheAreaIsLoadedWhole()
    {
        // The upper bridge runs east out of the area and crosses a lower bridge there. The lower one
        // continues north to a bank that is 10 m higher.
        var map = new Map(
            Road(1, 2, At(5, 10), At(80, 10)),
            Road(2, 1, At(60, 7), At(60, 25)),
            Road(3, 1, At(60, 25), At(60, 80)));
        static double Height(double x, double y) => y > 70 ? 510 : 500;

        Scene small = await SceneOf(map, Height, Request());
        Scene large = await SceneOf(map, Height, Request(100, 100));

        Assert.Equal(Top(large, 1), Top(small, 1), 0.05);
    }

    [Fact]
    public async Task ALowerBridgeCrossedAtACornerOfTheUpperOneIsLoadedWhole()
    {
        var map = new Map(
            Road(1, 2, At(5, 10), At(60, 10), At(80, 10)),
            Road(2, 1, At(60, 7), At(60, 25)),
            Road(3, 1, At(60, 25), At(60, 80)));
        static double Height(double x, double y) => y > 70 ? 510 : 500;

        Scene small = await SceneOf(map, Height, Request());
        Scene large = await SceneOf(map, Height, Request(100, 100));

        Assert.Equal(Top(large, 1), Top(small, 1), 0.05);
    }

    [Fact]
    public async Task TheGroundUnderTheWholeWidthOfADeckIsReadAlsoBeyondTheArea()
    {
        // A deck of 100 m width; the road under it rises 10 m, 40 m north of the crossing.
        var deck = new MapWay
        {
            Id = new FeatureId("osm:way/1"),
            Kind = MapWayKind.Road,
            Class = "residential",
            Line = [At(5, 10), At(15, 10)],
            WidthMetres = 100,
            Bridge = true,
            Layer = 1,
        };
        var map = new Map(deck, Road(2, 0, At(10, 2), At(10, 18)));
        static double Height(double x, double y) => y > 13 && y < 14.5 ? 510 : 500;
        var near = new SceneRequest
        {
            Frame = Request().Frame,
            RequestedArea = SceneFootprint.FromQuad(new GeoQuad(At(2, 2), At(18, 2), At(18, 10), At(2, 10))),
            LoadedArea = new GeoBounds(48, 9, 48 + (10.5 * Step), 9 + (20 * Step)),
            SmallestDetailMetres = 4,
            Time = DateTimeOffset.UnixEpoch,
        };

        Scene small = await SceneOf(map, Height, near);
        Scene large = await SceneOf(map, Height, Request());

        Assert.Equal(Top(large, 1), Top(small, 1), 0.05);
    }

    [Fact]
    public async Task ADeckThatEndsOnABridgeOutsideTheAreaTakesItsHeight()
    {
        // way/1 ends on the middle of way/2, which runs outside the small area and crosses a road there.
        var map = new Map(
            Road(1, 1, At(10, 10), At(60, 10)),
            Road(2, 1, At(60, -10), At(60, 10), At(60, 40)),
            Road(3, 0, At(55, 0), At(65, 0)));

        Scene small = await SceneOf(map, (_, _) => 400, Request());
        Scene large = await SceneOf(map, (_, _) => 400, Request(north: 60, east: 80));

        // way/2 is 405.5 m over the road, 10 steps from its start, and falls to 400 m at 50 steps. The road
        // is 6 m wide, so the level reaches 3 m further; the joint is 20 steps from the start of 11.12 m.
        Assert.Equal(404.15, Top(small, 1), 0.05);
        Assert.Equal(Top(large, 1), Top(small, 1), 0.001);
    }

    [Fact]
    public async Task AllBridgesOfOneOutlineAreLoaded()
    {
        // Two bridge ways in one outline; the longer one, outside the area, carries the deck.
        var outline = new MapBridgeOutline
        {
            Id = new FeatureId("osm:way/9"),
            Area = new MapPolygon { Outer = [At(5, 5), At(15, 5), At(15, 60), At(5, 60)] },
        };
        var map = new Map(outline, Road(1, 1, At(8, 10), At(8, 18)), Road(2, 1, At(12, 25), At(12, 58)));

        Scene small = await SceneOf(map, (x, y) => 500, Request());
        Scene large = await SceneOf(map, (x, y) => 500, Request(100, 100));

        // The deck of the outline is the one of the longer way, so the shorter one has none at either size.
        Assert.Equal("osm:way/2", Assert.Single(large.Bridges).Id!.Value.Value);
        Assert.DoesNotContain(small.Bridges, b => b.Id!.Value.Value == "osm:way/1");
    }

    [Fact]
    public async Task ABridgeThatIsTooLongToFollowIsReported()
    {
        // Forty pieces of 220 m each, one after the other.
        MapWay[] pieces = [.. Enumerable.Range(0, 40)
            .Select(i => Road(100 + i, 1, At(10, 10 + (i * 20)), At(10, 30 + (i * 20))))];

        Scene scene = await SceneOf(new Map(pieces), (x, y) => 500, Request());

        Assert.Contains(scene.Report.Notices, n => n.Code == "scene.bridges-incomplete");
    }

    [Theory]
    [InlineData("river", 504)]
    [InlineData("canal", 504)]
    [InlineData("stream", 500)]
    [InlineData("ditch", 500)]
    public async Task OnlyLinesOfRiversAndCanalsLiftABridge(string waterway, double expected)
    {
        var line = new MapWay
        {
            Id = new FeatureId("osm:way/2"),
            Kind = MapWayKind.Waterway,
            Class = waterway,
            Line = [At(10, 5), At(10, 15)],
        };
        // Long enough to rise 4 m at the 10 percent of a road deck.
        var map = new Map(Road(1, 1, At(3, 10), At(17, 10)), line);

        Scene scene = await SceneOf(map, (x, y) => 500, Request());

        // 3 m above the water and 1 m of deck; 1 cm of curvature aside.
        LocalPoint middle = scene.Frame.ToLocal(
            new GeoPosition(At(10, 10).LatitudeDegrees, At(10, 10).LongitudeDegrees, expected, VerticalReference.MeanSeaLevel));
        Assert.Equal(middle.UpMetres, Top(scene, 1), 0.1);
    }

    [Fact]
    public void AWindmillMappedAsAnAreaIsFifteenMetresHigh()
    {
        var building = new MapBuilding
        {
            Id = new FeatureId("osm:way/1"),
            Area = new MapPolygon { Outer = [At(0, 0), At(1, 0), At(1, 1), At(0, 1)] },
            Type = "windmill",
        };
        ImmutableArray<PlanePoint> square = [new(0, 0), new(8, 0), new(8, 8), new(0, 8)];

        HeightResult result = HeightRule.Apply(building, "windmill", square, 0, "test", new NoticeCounts());

        Assert.Equal(15, result.TopUpMetres.Value);
    }

    private static HeightResult Roofed(double? height, double? levels, int floors = 2)
    {
        var building = new MapBuilding
        {
            Id = new FeatureId("osm:way/1"),
            Area = new MapPolygon { Outer = [At(0, 0), At(1, 0), At(1, 1), At(0, 1)] },
            Type = "house",
            Levels = floors,
            Roof = RoofShape.Gabled,
            RoofHeightMetres = height,
            RoofAngleDegrees = height.HasValue ? 45 : null,
            RoofLevels = levels,
        };
        ImmutableArray<PlanePoint> square = [new(0, 0), new(10, 0), new(10, 10), new(0, 10)];

        return HeightRule.Apply(building, "house", square, 0, "test", new NoticeCounts());
    }

    [Fact]
    public void ARoofHeightOfZeroIsAFlatRoofWhateverTheShapeSays()
    {
        HeightResult result = Roofed(0, null);

        Assert.Equal(RoofShape.Flat, result.Roof.Value);
        Assert.Equal(0, result.RoofHeightMetres.Value);
        Assert.Equal(6, result.TopUpMetres.Value);
    }

    [Fact]
    public void RoofLevelsOfZeroGiveNoHeightAndTheNextRuleApplies()
    {
        HeightResult result = Roofed(null, 0);

        // Half of 10 m at 35 degrees.
        Assert.Equal(RoofShape.Gabled, result.Roof.Value);
        Assert.Equal(3.501, result.RoofHeightMetres.Value, 0.001);
    }

    [Theory]
    [InlineData("0.25", 0.25)]
    [InlineData("0.5", 0.5)]
    [InlineData("1.5", 1.5)]
    public void PartsOfARoofLevelAreRead(string text, double expected)
    {
        var counts = new NoticeCounts();

        MapData data = Read(Tags("building", "house", "roof:levels", text), counts);

        Assert.Equal(expected, Assert.Single(data.Buildings).RoofLevels);
        Assert.Equal(0, counts.Count("map.tag.invalid"));

        // 3 m for a whole level.
        Assert.Equal(expected * 3, Roofed(null, expected).RoofHeightMetres.Value, 0.001);
    }

    // A house of 1 x 1 degree corners at sea, 10 m wide in the roof rule: half of it at 35 degrees is 3.501 m.
    [Fact]
    public void NoFloorAboveGroundWithARoofPutsTheRoofOnTheGround()
    {
        HeightResult result = Roofed(null, null, 0);

        Assert.Equal(result.RoofHeightMetres.Value, result.TopUpMetres.Value);
        Assert.Equal(3.501, result.TopUpMetres.Value, 0.001);
        Assert.Equal(3, Roofed(null, 1, 0).TopUpMetres.Value, 0.001);

        // A tagged roof height is the whole height then.
        Assert.Equal(2, Roofed(2, null, 0).TopUpMetres.Value, 0.001);
    }

    [Fact]
    public void ABuildingInTheGroundWithoutARoofIsLeftOut()
    {
        var counts = new NoticeCounts();
        MapBuilding building = Assert.Single(Read(
            Tags("building", "house", "building:levels", "0", "building:levels:underground", "1"), counts).Buildings);

        Assert.True(HeightRule.Underground(building));
        Assert.False(HeightRule.Underground(Copy(building, building.Levels, height: 3)));
        Assert.False(HeightRule.Underground(Copy(building, building.Levels, roof: RoofShape.Gabled)));
        Assert.Equal(0, counts.Count("map.tag.invalid"));
    }

    [Fact]
    public void NoFloorAboveGroundAloneIsAsIfUntagged()
    {
        var counts = new NoticeCounts();
        MapBuilding building = Assert.Single(Read(Tags("building", "house", "building:levels", "0"), counts).Buildings);

        Assert.False(HeightRule.Underground(building));
        Assert.Equal(0, counts.Count("map.tag.invalid"));
        ImmutableArray<PlanePoint> outline = [new(0, 0), new(10, 0), new(10, 10), new(0, 10)];
        float Top(MapBuilding b) => HeightRule.Apply(b, b.Type, outline, 0, "osm", new NoticeCounts()).TopUpMetres.Value;
        Assert.Equal(Top(Copy(building, null)), Top(building));
    }

    private static MapBuilding Copy(MapBuilding b, int? levels, double? height = null, RoofShape? roof = null) => new()
    {
        Id = b.Id,
        Area = b.Area,
        Type = b.Type,
        Levels = levels,
        UndergroundLevels = b.UndergroundLevels,
        HeightMetres = height,
        Roof = roof,
    };

    private static TagsCollection Tags(params string[] values)
    {
        var tags = new TagsCollection();
        for (int i = 0; i < values.Length; i += 2)
        {
            tags.Add(values[i], values[i + 1]);
        }

        return tags;
    }

    private static MapData Read(TagsCollection tags, NoticeCounts counts)
    {
        var nodes = new Dictionary<long, Node>
        {
            [1] = new Node { Id = 1, Latitude = 0, Longitude = 0 },
            [2] = new Node { Id = 2, Latitude = 0, Longitude = 1 },
            [3] = new Node { Id = 3, Latitude = 1, Longitude = 1 },
        };
        var ways = new Dictionary<long, Way> { [1] = new Way { Id = 1, Nodes = [1, 2, 3, 1], Tags = tags } };
        return OsmFeatures.Read(nodes, ways, [], null, counts);
    }

    [Theory]
    [InlineData("canal")]
    [InlineData("stream")]
    [InlineData("ditch")]
    [InlineData("rapids")]
    public void FlowingWaterIsNotStandingWater(string water)
    {
        MapData data = Read(Tags("natural", "water", "water", water), new NoticeCounts());

        Assert.Equal(WaterKind.River, Assert.Single(data.Water).Kind);
    }

    [Theory]
    [InlineData("min_height")]
    [InlineData("building:min_level")]
    [InlineData("roof:levels")]
    [InlineData("roof:height")]
    public void ATaggedZeroIsAValue(string key)
    {
        var counts = new NoticeCounts();

        Read(Tags("building", "house", key, "0"), counts);

        Assert.Equal(0, counts.Count("map.tag.invalid"));
    }
}
