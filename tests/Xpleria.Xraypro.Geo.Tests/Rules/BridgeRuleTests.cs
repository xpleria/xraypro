using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Tests.Rules;

// The examples of the bridge rule in the design. Positions are written as metres east and north:
// longitude and latitude stand for them, and the projection of the test hands them through.
public sealed class BridgeRuleTests
{
    private static GeoPoint At(double east, double north) => new(north / 1000, east / 1000);

    private static PlanePoint Plane(GeoPoint point) =>
        new((float)(point.LongitudeDegrees * 1000), (float)(point.LatitudeDegrees * 1000));

    private static MapWay Way(
        string id, double east0, double north0, double east1, double north1,
        bool bridge = false, double width = 10, int? layer = null, double? physical = null,
        MapWayKind kind = MapWayKind.Road, string type = "residential") => new()
        {
            Id = new FeatureId(id),
            Kind = kind,
            Class = type,
            MaxPhysicalHeightMetres = physical,
            Line = [At(east0, north0), At(east1, north1)],
            WidthMetres = width,
            Bridge = bridge,
            Layer = layer ?? (bridge ? 1 : 0),
        };

    // Ends at 400 m; the ground 399 m between them, except at the ends.
    private static double? Ground(PlanePoint point) =>
        point.EastMetres is <= 1 or >= 59 ? 400 : 399;

    private static BridgeDeck Single(NoticeCounts counts, params MapWay[] ways) => Assert.Single(
        BridgeRule.Build(new MapData { Ways = [.. ways] }, Plane, Ground, "osm", counts));

    private static double TopAt(BridgeDeck deck, double east)
    {
        DeckSection[] sections = [.. deck.Sections.Value];
        for (int i = 1; i < sections.Length; i++)
        {
            double a = (sections[i - 1].Left.EastMetres + sections[i - 1].Right.EastMetres) / 2.0;
            double b = (sections[i].Left.EastMetres + sections[i].Right.EastMetres) / 2.0;
            if (east >= Math.Min(a, b) - 1e-3 && east <= Math.Max(a, b) + 1e-3)
            {
                double t = (east - a) / (b - a);
                return sections[i - 1].UpMetres + (t * (sections[i].UpMetres - sections[i - 1].UpMetres));
            }
        }

        throw new InvalidOperationException("The deck does not reach this place.");
    }

    [Theory]
    [InlineData(30, 30, 404.5)]
    [InlineData(30, 25, 404.5)]
    [InlineData(15, 20, 404.5)]
    [InlineData(15, 30, 403.375)]
    [InlineData(15, 60, 400)]
    public void OneCrossingLiftsTheDeckOverItsFullWidth(double road, double east, double expected)
    {
        BridgeDeck deck = Single(
            new NoticeCounts(), Way("osm:way/1", 0, 0, 60, 0, bridge: true),
            Way("osm:way/2", road, -20, road, 20, physical: 4.5));

        Assert.Equal(expected, TopAt(deck, east), 0.01);
        Assert.Equal(ValueOrigin.Estimated, deck.Sections.Origin);
        Assert.Equal("bridge/1", deck.Sections.Method);
    }

    [Theory]
    [InlineData(10, 404.5)]
    [InlineData(35, 406.5)]
    [InlineData(45, 406.5)]
    public void TwoCrossingsAreJoinedByATautLine(double east, double expected)
    {
        // The second road lies 2 m higher than the first, so its deck needs 406.5 m.
        static double? Terrain(PlanePoint p) => p.EastMetres is <= 1 or >= 59 ? 400 : p.EastMetres > 30 ? 401 : 399;
        var data = new MapData
        {
            Ways =
            [
                Way("osm:way/1", 0, 0, 60, 0, bridge: true),
                Way("osm:way/2", 15, -20, 15, 20, physical: 4.5),
                Way("osm:way/3", 40, -20, 40, 20, physical: 4.5),
            ],
        };

        BridgeDeck deck = Assert.Single(BridgeRule.Build(data, Plane, Terrain, "osm", new NoticeCounts()));

        Assert.Equal(expected, TopAt(deck, east), 0.01);
    }

    // The other points of the table on the design page: crossing in the middle (30), at a quarter (15) and two
    // crossings (15 and 40), each with the clearance mapped and assumed. Ends lie at 400 m.
    [Theory]
    [InlineData(30, 0, true, 0, 400)]
    [InlineData(30, 0, true, 12.5, 402.25)]
    [InlineData(30, 0, true, 35, 404.5)]
    [InlineData(30, 0, true, 60, 400)]
    [InlineData(30, 0, false, 0, 400)]
    [InlineData(30, 0, false, 35, 402.5)]
    [InlineData(30, 0, false, 60, 400)]
    [InlineData(15, 0, true, 0, 400)]
    [InlineData(15, 0, true, 10, 404.5)]
    [InlineData(15, 0, false, 10, 401)]
    [InlineData(15, 0, false, 60, 400)]
    [InlineData(15, 40, true, 20, 405.3)]
    [InlineData(15, 40, true, 60, 400)]
    [InlineData(15, 40, false, 20, 402)]
    public void TheDeckHasTheListedHeightsAndIsMarkedAsEstimated(
        double first, double second, bool mapped, double east, double expected)
    {
        static double? Terrain(PlanePoint p) => p.EastMetres is <= 1 or >= 59 ? 400 : p.EastMetres > 30.5 ? 401 : 399;
        double? clearance = mapped ? 4.5 : null;
        var ways = new List<MapWay>
        {
            Way("osm:way/1", 0, 0, 60, 0, bridge: true),
            Way("osm:way/2", first, -20, first, 20, physical: clearance),
        };
        if (second > 0)
        {
            ways.Add(Way("osm:way/3", second, -20, second, 20, physical: clearance));
        }

        var counts = new NoticeCounts();

        BridgeDeck deck = Assert.Single(BridgeRule.Build(new MapData { Ways = [.. ways] }, Plane, Terrain, "osm", counts));

        Assert.Equal(expected, TopAt(deck, east), 0.01);
        Assert.Equal(ValueOrigin.Estimated, deck.Sections.Origin);
        Assert.Equal("bridge/1", deck.Sections.Method);
        Assert.Equal(1, counts.Count("bridge.estimated"));
    }

    [Fact]
    public void ADeckOverASlopingDeckClearsItsHighestPointWithinTheCrossing()
    {
        // The lower deck runs north from 400 m to 410 m over 100 m; it rises 1 m in 10 m.
        // Its own crossing is at layer 1, the upper one at layer 2 crosses it halfway, 10 m wide,
        // so the highest point under the upper deck is at north 55: 405.5 m. 405.5 + 4.5 + 1 = 411.
        static double? Terrain(PlanePoint p) => p.NorthMetres <= -49 ? 400 : p.NorthMetres >= 49 ? 410 : 400;
        var data = new MapData
        {
            Ways =
            [
                Way("osm:way/1", 30, -50, 30, 50, bridge: true),
                Way("osm:way/2", 0, 0, 60, 0, bridge: true, layer: 2),
            ],
        };

        IReadOnlyList<BridgeDeck> decks = BridgeRule.Build(data, Plane, Terrain, "osm", new NoticeCounts());

        Assert.Equal(411, TopAt(decks[1], 30), 0.01);
    }

    [Fact]
    public void AMappedHeightIsLevelAtTheCrossingAndWins()
    {
        var data = new MapData
        {
            Ways = [Way("osm:way/1", 0, 0, 60, 0, bridge: true), Way("osm:way/2", 30, -20, 30, 20)],
            BridgeOutlines =
            [
                new MapBridgeOutline
                {
                    Id = new FeatureId("osm:way/3"),
                    Area = new MapPolygon { Outer = [At(0, -5), At(60, -5), At(60, 5), At(0, 5)] },
                    HeightMetres = 3,
                },
            ],
        };
        var counts = new NoticeCounts();

        BridgeDeck deck = Assert.Single(BridgeRule.Build(data, Plane, Ground, "osm", counts));

        // Lowest ground under the outline 399 m, so the top is 402 m: less room than 4.5 m.
        Assert.Equal(402, TopAt(deck, 30), 0.01);
        Assert.Equal(400, TopAt(deck, 0), 0.01);
        Assert.Equal(ValueOrigin.Tagged, deck.Sections.Origin);
        Assert.Equal(1, counts.Count("bridge.clearance-short"));
        Assert.Equal(0, counts.Count("bridge.estimated"));
    }

    [Fact]
    public void ACrossingUnderAnEndLiftsTheEndAndSaysSo()
    {
        var counts = new NoticeCounts();

        BridgeDeck deck = Single(
            counts, Way("osm:way/1", 0, 0, 60, 0, bridge: true), Way("osm:way/2", 3, -20, 3, 20, physical: 4.5));

        // The road is 10 m wide and reaches under the end; it lies at 399 m: 399 + 4.5 + 1.
        Assert.Equal(404.5, TopAt(deck, 0), 0.01);
        Assert.Equal(1, counts.Count("bridge.step"));
    }

    // A road at 399 m under the middle, under the quarter, and two roads of which the second lies at
    // 401 m. From ends at 400 m no road deck rises more than 1 m in 10.
    [Theory]
    [InlineData(30, 0, 30, 403)]
    [InlineData(30, 0, 25, 402.5)]
    [InlineData(15, 0, 20, 402)]
    [InlineData(15, 0, 30, 401.5)]
    [InlineData(15, 40, 10, 401)]
    [InlineData(15, 40, 35, 402.5)]
    [InlineData(15, 40, 45, 401.5)]
    public void ARoadDeckGivesUpClearanceForItsGreatestSlope(double first, double second, double east, double expected)
    {
        static double? Terrain(PlanePoint p) => p.EastMetres is <= 1 or >= 59 ? 400 : p.EastMetres > 30.5 ? 401 : 399;
        var ways = new List<MapWay> { Way("osm:way/1", 0, 0, 60, 0, bridge: true), Way("osm:way/2", first, -20, first, 20) };
        if (second > 0)
        {
            ways.Add(Way("osm:way/3", second, -20, second, 20));
        }

        var counts = new NoticeCounts();

        BridgeDeck deck = Assert.Single(BridgeRule.Build(new MapData { Ways = [.. ways] }, Plane, Terrain, "osm", counts));

        Assert.Equal(expected, TopAt(deck, east), 0.01);
        Assert.Equal(1, counts.Count("bridge.clearance-short"));
    }

    [Theory]
    [InlineData(MapWayKind.Railway, "rail", 400.9)]
    [InlineData(MapWayKind.Road, "residential", 403)]
    [InlineData(MapWayKind.Road, "footway", 404.5)]
    public void TheGreatestSlopeDependsOnWhatTheDeckCarries(MapWayKind kind, string type, double middle)
    {
        BridgeDeck deck = Single(
            new NoticeCounts(), Way("osm:way/1", 0, 0, 60, 0, bridge: true, kind: kind, type: type),
            Way("osm:way/2", 30, -20, 30, 20, type: "residential"));

        // 30 m from each end at 3, 10 and 20 percent; 404.5 m is all that the road below asks for.
        Assert.Equal(middle, TopAt(deck, 30), 0.01);
    }

    [Fact]
    public void ADeckIsNeverLoweredBelowTheLineBetweenItsEnds()
    {
        // The ground itself climbs 9 m over the 60 m, more than a road deck may.
        static double? Terrain(PlanePoint p) => p.EastMetres >= 59 ? 409 : p.EastMetres <= 1 ? 400 : 399;
        var data = new MapData
        {
            Ways = [Way("osm:way/1", 0, 0, 60, 0, bridge: true), Way("osm:way/2", 30, -20, 30, 20)],
        };

        BridgeDeck deck = Assert.Single(BridgeRule.Build(data, Plane, Terrain, "osm", new NoticeCounts()));

        Assert.Equal(404.5, TopAt(deck, 30), 0.01);
    }

    // A railway deck over a road: 3 percent gives the deck's top 400.75 m at the edges of the crossing, 25 m
    // from the ends.
    [Theory]
    [InlineData(399.0, 1.0)]
    [InlineData(400.25, 0.5)]
    [InlineData(400.6, 0.3)]
    public void ALoweredDeckGetsThinner(double road, double thickness)
    {
        double? Terrain(PlanePoint p) => p.EastMetres is <= 1 or >= 59 ? 400 : road;
        var data = new MapData
        {
            Ways =
            [
                Way("osm:way/1", 0, 0, 60, 0, bridge: true, kind: MapWayKind.Railway, type: "rail"),
                Way("osm:way/2", 30, -20, 30, 20),
            ],
        };

        BridgeDeck deck = Assert.Single(BridgeRule.Build(data, Plane, Terrain, "osm", new NoticeCounts()));

        Assert.Equal(thickness, deck.ThicknessMetres.Value, 0.001);
    }

    [Fact]
    public void OnlyTheGroundOnTheCentreLineOfTheLowerWayCounts()
    {
        // A bank 3 m high beside the lower road, within its width of 10 m.
        static double? Terrain(PlanePoint p) =>
            p.EastMetres is <= 1 or >= 59 ? 400 : p.EastMetres is > 33 and < 35 ? 402 : 399;
        var data = new MapData
        {
            Ways = [Way("osm:way/1", 0, 0, 60, 0, bridge: true), Way("osm:way/2", 30, -20, 30, 20, physical: 4.5)],
        };

        BridgeDeck deck = Assert.Single(BridgeRule.Build(data, Plane, Terrain, "osm", new NoticeCounts()));

        Assert.Equal(404.5, TopAt(deck, 30), 0.01);
    }

    [Fact]
    public void AnEndOnTheSlopeOfTheEmbankmentIsMovedOut()
    {
        // The ground climbs west of the mapped start from 397 m to 400 m over 6 m and stays there.
        static double? Terrain(PlanePoint p) =>
            p.EastMetres >= 0 ? (p.EastMetres >= 59 ? 400 : 397) : Math.Min(400, 397 - (p.EastMetres / 2.0));
        var data = new MapData
        {
            Ways = [Way("osm:way/1", 0, 0, 60, 0, bridge: true), Way("osm:way/2", -30, 0, 0, 0)],
        };

        BridgeDeck deck = Assert.Single(BridgeRule.Build(data, Plane, Terrain, "osm", new NoticeCounts()));

        Assert.Equal(400, TopAt(deck, -6), 0.01);
        Assert.Equal(400, TopAt(deck, 30), 0.01);
        Assert.Equal(-6, deck.Sections.Value.Min(s => s.Left.EastMetres), 0.01);
    }

    // The ground climbs north of the deck: a footway beside the service road goes up that bank, and only
    // a deck that is a path itself may follow it.
    [Theory]
    [InlineData("service", 0)]
    [InlineData("footway", -9.487)]
    public void OnlyAPathContinuesAlongASidePath(string deckType, double westEnd)
    {
        static double? Terrain(PlanePoint p) => p.EastMetres < 0 && p.NorthMetres > 1 ? 403 : 400;
        var ways = new List<MapWay>
        {
            Way("osm:way/1", 0, 0, 60, 0, bridge: true, type: deckType),
            Way("osm:way/3", -30, 10, 0, 0, type: "footway"),
        };
        if (deckType == "service")
        {
            ways.Add(Way("osm:way/2", -30, 0, 0, 0, type: "service"));
        }

        BridgeDeck deck = Assert.Single(
            BridgeRule.Build(new MapData { Ways = [.. ways] }, Plane, Terrain, "osm", new NoticeCounts()));

        // The path is followed to the highest ground first reached, 4 m along it for the footway.
        double west = deck.Sections.Value.Min(s => (s.Left.EastMetres + s.Right.EastMetres) / 2.0);
        Assert.True(westEnd == 0 ? Math.Abs(west) < 0.01 : west < -0.5 && west >= westEnd - 0.01);
    }

    [Fact]
    public void AWayThatTurnsBackBesideTheDeckDoesNotContinueIt()
    {
        static double? Terrain(PlanePoint p) => p.NorthMetres > 1 ? 403 : 400;
        var data = new MapData
        {
            Ways = [Way("osm:way/1", 0, 0, 60, 0, bridge: true), Way("osm:way/2", 0, 0, 30, 8)],
        };

        BridgeDeck deck = Assert.Single(BridgeRule.Build(data, Plane, Terrain, "osm", new NoticeCounts()));

        Assert.Equal(0, deck.Sections.Value.Min(s => (s.Left.EastMetres + s.Right.EastMetres) / 2.0), 0.01);
        Assert.Equal(400, TopAt(deck, 0), 0.01);
    }

    [Fact]
    public void AMappedHeightCountsFromTheEndsAsMapped()
    {
        // The mapped ends lie at 399 m on two embankments that reach 402 m; 400 m between them.
        static double? Terrain(PlanePoint p) =>
            p.EastMetres is < 0 or > 60 ? 402 : p.EastMetres is <= 1 or >= 59 ? 399 : 400;
        var data = new MapData
        {
            Ways =
            [
                Way("osm:way/1", 0, 0, 60, 0, bridge: true),
                Way("osm:way/2", -30, 0, 0, 0),
                Way("osm:way/3", 60, 0, 90, 0),
            ],
            BridgeOutlines =
            [
                new MapBridgeOutline
                {
                    Id = new FeatureId("osm:way/4"),
                    Area = new MapPolygon { Outer = [At(10, -5), At(50, -5), At(50, 5), At(10, 5)] },
                    HeightMetres = 3,
                },
            ],
        };

        BridgeDeck deck = Assert.Single(BridgeRule.Build(data, Plane, Terrain, "osm", new NoticeCounts()));

        Assert.Equal(402, TopAt(deck, 30), 0.01);
    }

    [Fact]
    public void TheOrderOfTheInputDoesNotChangeTheDecks()
    {
        MapWay[] ways =
        [
            Way("osm:way/1", 0, 0, 20, 0, bridge: true),
            Way("osm:way/4", 60, 0, 20, 0, bridge: true),
            Way("osm:way/5", 20, 0, 20, 30, bridge: true),
            Way("osm:way/2", 30, -20, 30, 20),
        ];

        IReadOnlyList<BridgeDeck> forward = Build(ways);
        IReadOnlyList<BridgeDeck> backward = Build([.. ways.AsEnumerable().Reverse()]);

        Assert.Equal(forward.Select(d => d.Id), backward.Select(d => d.Id));
        Assert.All(forward.Zip(backward), p => Assert.Equal(p.First.Sections.Value, p.Second.Sections.Value));
    }

    private static IReadOnlyList<BridgeDeck> Build(params MapWay[] ways) =>
        BridgeRule.Build(new MapData { Ways = [.. ways] }, Plane, Ground, "osm", new NoticeCounts());

    // 60 m over a road in the middle: 403 m there, so 402 m at 20 m.
    [Fact]
    public void ABridgeInTwoPiecesHasTheProfileOfOneWay()
    {
        MapWay road = Way("osm:way/2", 30, -20, 30, 20);
        BridgeDeck whole = Assert.Single(Build(Way("osm:way/1", 0, 0, 60, 0, bridge: true), road));

        IReadOnlyList<BridgeDeck> pieces = Build(
            Way("osm:way/1", 0, 0, 20, 0, bridge: true), Way("osm:way/3", 20, 0, 60, 0, bridge: true, layer: 2), road);

        Assert.Equal(["osm:way/1", "osm:way/3"], pieces.Select(d => d.Id!.Value.Value));
        Assert.Equal(402, TopAt(pieces[0], 20), 0.01);
        Assert.Equal(402, TopAt(pieces[1], 20), 0.01);
        Assert.Equal(403, TopAt(pieces[1], 30), 0.01);
        Assert.Equal(TopAt(whole, 10), TopAt(pieces[0], 10), 0.001);
        Assert.Equal(TopAt(whole, 45), TopAt(pieces[1], 45), 0.001);
    }

    [Fact]
    public void ABranchMeetsItsDeckWithoutAStep()
    {
        // Three bridge ways at 20 m: the two straight ones are one deck, the third ends on its middle.
        IReadOnlyList<BridgeDeck> decks = Build(
            Way("osm:way/1", 0, 0, 20, 0, bridge: true), Way("osm:way/3", 20, 0, 60, 0, bridge: true),
            Way("osm:way/5", 20, 0, 20, 30, bridge: true), Way("osm:way/2", 30, -20, 30, 20));

        DeckSection[] branch = [.. decks[2].Sections.Value];
        Assert.Equal(402, branch.MinBy(s => s.Left.NorthMetres).UpMetres, 0.01);
        Assert.Equal(399, branch.MaxBy(s => s.Left.NorthMetres).UpMetres, 0.01);
        Assert.Equal(0, branch.Min(s => s.Left.NorthMetres), 0.01);
    }

    private static MapWay Bent(string id, params GeoPoint[] line) => new()
    {
        Id = new FeatureId(id), Kind = MapWayKind.Road, Class = "residential", Line = [.. line],
        WidthMetres = 10, Bridge = true, Layer = 1,
    };

    // Each deck ends on the middle of the other. way/1 crosses a road 10 m wide at 15 m; way/3 ends on it at 30 m.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OfTwoDecksThatEndOnEachOtherTheSmallerIdComesFirst(bool reversed)
    {
        static double? Level(PlanePoint p) => 400;
        MapWay[] ways =
        [
            Bent("osm:way/1", At(0, 0), At(30, 0), At(60, 20)),
            Bent("osm:way/3", At(30, 0), At(60, 20), At(60, 40)),
            Way("osm:way/2", 15, -20, 15, 20, physical: 4.5),
        ];
        var data = new MapData { Ways = [.. reversed ? ways.AsEnumerable().Reverse() : ways] };

        IReadOnlyList<BridgeDeck> decks = BridgeRule.Build(data, Plane, Level, "osm", new NoticeCounts());

        // way/1: 405.5 m from 10 to 20 m, then straight to the ground at 30 + 36.056 m.
        double at30 = 405.5 - (5.5 * 10 / (10 + Math.Sqrt(1300)));
        Assert.Equal(400, Near(decks[0], 60, 20), 0.01);
        Assert.Equal(at30, Near(decks[0], 30, 0), 0.01);
        Assert.Equal(at30, Near(decks[1], 30, 0), 0.01);
        Assert.Equal(400, Near(decks[1], 60, 40), 0.01);
    }

    // The height of the section whose middle is nearest to a place.
    private static double Near(BridgeDeck deck, double east, double north) => deck.Sections.Value.MinBy(s =>
        Math.Pow(((s.Left.EastMetres + s.Right.EastMetres) / 2) - east, 2)
        + Math.Pow(((s.Left.NorthMetres + s.Right.NorthMetres) / 2) - north, 2)).UpMetres;

    [Fact]
    public void AMappedHeightOnOnePieceIsLevelUpToTheJoint()
    {
        var data = new MapData
        {
            Ways = [Way("osm:way/1", 0, 0, 20, 0, bridge: true), Way("osm:way/3", 20, 0, 60, 0, bridge: true)],
            BridgeOutlines =
            [
                new MapBridgeOutline
                {
                    Id = new FeatureId("osm:way/4"),
                    Area = new MapPolygon { Outer = [At(0, -5), At(20, -5), At(20, 5), At(0, 5)] },
                    HeightMetres = 6,
                },
            ],
        };

        IReadOnlyList<BridgeDeck> decks = BridgeRule.Build(data, Plane, Ground, "osm", new NoticeCounts());

        // Lowest ground under the outline 399 m. Level from the middle of the way to the joint, then down.
        Assert.Equal(405, TopAt(decks[0], 10), 0.01);
        Assert.Equal(405, TopAt(decks[0], 20), 0.01);
        Assert.Equal(405, TopAt(decks[1], 20), 0.01);
        Assert.Equal(402.5, TopAt(decks[1], 40), 0.01);
        Assert.Equal(ValueOrigin.Tagged, decks[0].Sections.Origin);
        Assert.Equal(ValueOrigin.Estimated, decks[1].Sections.Origin);
    }

    // The branch falls from 402 m to the ground at 399 m: 10 percent over 30 m, 30 percent over 10 m.
    [Theory]
    [InlineData(30, 0)]
    [InlineData(10, 1)]
    public void ADeckSteeperThanItsKindAllowsIsCounted(double length, int steep)
    {
        var counts = new NoticeCounts();
        var data = new MapData
        {
            Ways =
            [
                Way("osm:way/1", 0, 0, 20, 0, bridge: true), Way("osm:way/3", 20, 0, 60, 0, bridge: true),
                Way("osm:way/5", 20, 0, 20, length, bridge: true), Way("osm:way/2", 30, -20, 30, 20),
            ],
        };

        BridgeRule.Build(data, Plane, Ground, "osm", counts);

        Assert.Equal(steep, counts.Count("bridge.steep"));
    }

    [Fact]
    public void AWayOnTheGroundKeepsTwoPiecesApart()
    {
        IReadOnlyList<BridgeDeck> decks = Build(
            Way("osm:way/1", 0, 0, 20, 0, bridge: true), Way("osm:way/3", 20, 0, 60, 0, bridge: true),
            Way("osm:way/2", 20, 0, 20, 30));

        // Each ends on the ground at 20 m: 399 m.
        Assert.Equal(399, TopAt(decks[0], 20), 0.01);
        Assert.Equal(399, TopAt(decks[1], 20), 0.01);
    }
}
