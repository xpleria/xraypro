using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Tests.Map;

public sealed class OsmFeaturesTests
{
    private static OsmTags Tags(params string[] values)
    {
        var tags = new List<OsmTag>();
        for (int i = 0; i < values.Length; i += 2) tags.Add(new OsmTag(values[i], values[i + 1]));
        return new OsmTags([.. tags]);
    }

    private static Dictionary<long, OsmNode> Nodes() => new()
    {
        [1] = new OsmNode(1, 0, 0, OsmTags.None),
        [2] = new OsmNode(2, 0, 10, OsmTags.None),
        [3] = new OsmNode(3, 10, 10, OsmTags.None),
        [4] = new OsmNode(4, 10, 0, OsmTags.None),
        [5] = new OsmNode(5, 2, 2, OsmTags.None),
        [6] = new OsmNode(6, 2, 3, OsmTags.None),
        [7] = new OsmNode(7, 3, 3, OsmTags.None),
        [8] = new OsmNode(8, 3, 2, OsmTags.None),
    };

    [Fact]
    public void ACountOfOneReadsAsOne()
    {
        var counts = new NoticeCounts();
        counts.Add("a", "{0} decks are low", one: "{0} deck is low");
        counts.Add("b", "{0} decks are steep", "{0} deck is steep", 2);

        Assert.Equal(["1 deck is low.", "2 decks are steep."], counts.ToNotices().Select(n => n.Text));
    }

    [Fact]
    public void BuildingPartsInheritTypeAndTagsAreParsed()
    {
        var ways = new Dictionary<long, OsmWay>
        {
            [1] = new OsmWay(1, [1, 2, 3, 4, 1], Tags("building", "house", "height", "12'6\"", "building:levels", "2")),
            [2] = new OsmWay(2, [5, 6, 7, 8, 5], Tags("building:part", "yes", "height", "bad")),
        };
        var counts = new NoticeCounts();
        MapData result = OsmFeatures.Read(Nodes(), ways, [], null, counts);
        MapBuilding building = Assert.Single(result.Buildings);
        Assert.Equal("house", building.Type);
        Assert.Equal(3.81, building.HeightMetres!.Value, 8);
        Assert.Equal(2, building.Levels);
        // The part is small, so the outline is drawn beside it.
        Assert.Equal(["osm:way/1", "osm:way/2"], building.Parts.Select(p => p.Id.Value));
        Assert.All(building.Parts, p => Assert.Equal("house", p.Type));
        Assert.Equal(1, counts.Count("map.tag.invalid"));
    }

    [Fact]
    public void MultipolygonHasIslandAndDoesNotDuplicateMembers()
    {
        var ways = new Dictionary<long, OsmWay>
        {
            [1] = new OsmWay(1, [1, 2, 3], OsmTags.None),
            [2] = new OsmWay(2, [3, 4, 1], OsmTags.None),
            [3] = new OsmWay(3, [5, 6, 7, 8, 5], OsmTags.None),
        };
        var relation = new OsmRelation(9,
        [new OsmMember(OsmKind.Way, 1, "outer"), new OsmMember(OsmKind.Way, 2, "outer"), new OsmMember(OsmKind.Way, 3, "inner")],
            Tags("type", "multipolygon", "natural", "water"));
        MapData data = OsmFeatures.Read(Nodes(), ways, [relation], null, new NoticeCounts());
        var water = Assert.Single(data.Water);
        Assert.Equal("osm:relation/9", water.Id.Value);
        Assert.Equal(4, water.Outline.Length);
        Assert.Equal(4, Assert.Single(water.Islands).Length);
    }

    [Fact]
    public void LakeCutAtExtractEdgeClosesButInteriorBreakIsReported()
    {
        var nodes = Nodes();
        var ways = new Dictionary<long, OsmWay>
        {
            [1] = new OsmWay(1, [1, 5, 6, 2], Tags("natural", "water")),
            [2] = new OsmWay(2, [5, 6, 7], Tags("natural", "water", "name", "Lost lake")),
        };
        var counts = new NoticeCounts();
        MapData data = OsmFeatures.Read(nodes, ways, [], new GeoBounds(0, 0, 10, 10), counts);
        Assert.Equal("osm:way/1", Assert.Single(data.Water).Id.Value);
        Assert.Contains(counts.ToNotices(), n => n.Text.Contains("Lost lake", StringComparison.Ordinal));
    }

    [Fact]
    public void CoastlinesAndLayerDefaultsArePreserved()
    {
        var ways = new Dictionary<long, OsmWay>
        {
            [1] = new OsmWay(1, [1, 2], Tags("natural", "coastline")),
            [2] = new OsmWay(2, [1, 2], Tags("highway", "primary", "bridge", "yes")),
            [3] = new OsmWay(3, [2, 3], Tags("highway", "service")),
        };
        MapData data = OsmFeatures.Read(Nodes(), ways, [], null, new NoticeCounts());
        Assert.Single(data.Coastlines);
        Assert.Equal(1, data.Ways[0].Layer);
        Assert.Equal(0, data.Ways[1].Layer);
    }
}
