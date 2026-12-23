using OsmSharp;
using OsmSharp.Tags;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Tests.Map;

public sealed class OsmFeaturesTests
{
    private static TagsCollection Tags(params string[] values)
    {
        var tags = new TagsCollection();
        for (int i = 0; i < values.Length; i += 2) tags.Add(values[i], values[i + 1]);
        return tags;
    }

    private static Dictionary<long, Node> Nodes() => new()
    {
        [1] = new Node { Id = 1, Latitude = 0, Longitude = 0 },
        [2] = new Node { Id = 2, Latitude = 0, Longitude = 10 },
        [3] = new Node { Id = 3, Latitude = 10, Longitude = 10 },
        [4] = new Node { Id = 4, Latitude = 10, Longitude = 0 },
        [5] = new Node { Id = 5, Latitude = 2, Longitude = 2 },
        [6] = new Node { Id = 6, Latitude = 2, Longitude = 3 },
        [7] = new Node { Id = 7, Latitude = 3, Longitude = 3 },
        [8] = new Node { Id = 8, Latitude = 3, Longitude = 2 },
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
        var ways = new Dictionary<long, Way>
        {
            [1] = new Way { Id = 1, Nodes = [1, 2, 3, 4, 1], Tags = Tags("building", "house", "height", "12'6\"", "building:levels", "2") },
            [2] = new Way { Id = 2, Nodes = [5, 6, 7, 8, 5], Tags = Tags("building:part", "yes", "height", "bad") },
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
        var ways = new Dictionary<long, Way>
        {
            [1] = new Way { Id = 1, Nodes = [1, 2, 3] },
            [2] = new Way { Id = 2, Nodes = [3, 4, 1] },
            [3] = new Way { Id = 3, Nodes = [5, 6, 7, 8, 5] },
        };
        var relation = new Relation { Id = 9, Tags = Tags("type", "multipolygon", "natural", "water"), Members =
        [new RelationMember(1, "outer", OsmGeoType.Way), new RelationMember(2, "outer", OsmGeoType.Way), new RelationMember(3, "inner", OsmGeoType.Way)] };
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
        var ways = new Dictionary<long, Way>
        {
            [1] = new Way { Id = 1, Nodes = [1, 5, 6, 2], Tags = Tags("natural", "water") },
            [2] = new Way { Id = 2, Nodes = [5, 6, 7], Tags = Tags("natural", "water", "name", "Lost lake") },
        };
        var counts = new NoticeCounts();
        MapData data = OsmFeatures.Read(nodes, ways, [], new GeoBounds(0, 0, 10, 10), counts);
        Assert.Equal("osm:way/1", Assert.Single(data.Water).Id.Value);
        Assert.Contains(counts.ToNotices(), n => n.Text.Contains("Lost lake", StringComparison.Ordinal));
    }

    [Fact]
    public void CoastlinesAndLayerDefaultsArePreserved()
    {
        var ways = new Dictionary<long, Way>
        {
            [1] = new Way { Id = 1, Nodes = [1, 2], Tags = Tags("natural", "coastline") },
            [2] = new Way { Id = 2, Nodes = [1, 2], Tags = Tags("highway", "primary", "bridge", "yes") },
            [3] = new Way { Id = 3, Nodes = [2, 3], Tags = Tags("highway", "service") },
        };
        MapData data = OsmFeatures.Read(Nodes(), ways, [], null, new NoticeCounts());
        Assert.Single(data.Coastlines);
        Assert.Equal(1, data.Ways[0].Layer);
        Assert.Equal(0, data.Ways[1].Layer);
    }
}
