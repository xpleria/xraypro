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
        bool bridge = false, double width = 10, int? layer = null) => new()
        {
            Id = new FeatureId(id),
            Kind = MapWayKind.Road,
            Class = "residential",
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
            new NoticeCounts(), Way("osm:way/1", 0, 0, 60, 0, bridge: true), Way("osm:way/2", road, -20, road, 20));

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
                Way("osm:way/2", 15, -20, 15, 20),
                Way("osm:way/3", 40, -20, 40, 20),
            ],
        };

        BridgeDeck deck = Assert.Single(BridgeRule.Build(data, Plane, Terrain, "osm", new NoticeCounts()));

        Assert.Equal(expected, TopAt(deck, east), 0.01);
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
            counts, Way("osm:way/1", 0, 0, 60, 0, bridge: true), Way("osm:way/2", 3, -20, 3, 20));

        // The road is 10 m wide and reaches under the end, where the ground is 400 m: 400 + 4.5 + 1.
        Assert.Equal(405.5, TopAt(deck, 0), 0.01);
        Assert.Equal(1, counts.Count("bridge.step"));
    }

    [Fact]
    public void TheOrderOfTheInputDoesNotChangeTheDecks()
    {
        MapWay[] ways =
        [
            Way("osm:way/1", 0, 0, 30, 0, bridge: true),
            Way("osm:way/4", 60, 0, 30, 0, bridge: true),
            Way("osm:way/2", 15, -20, 15, 20),
        ];

        BridgeDeck forward = Single(new NoticeCounts(), ways);
        BridgeDeck backward = Single(new NoticeCounts(), [.. ways.Reverse()]);

        Assert.Equal("osm:way/1", forward.Id!.Value.Value);
        Assert.Equal(forward.Sections.Value, backward.Sections.Value);
    }
}
