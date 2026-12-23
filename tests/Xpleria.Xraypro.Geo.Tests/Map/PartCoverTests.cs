using OsmSharp;
using OsmSharp.Tags;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Tests.Map;

public sealed class PartCoverTests
{
    // A building of 100 by 100 units, and parts of it from west to east, south to north.
    private static MapBuilding Read(
        (string Key, string Value)[] tags, params (int West, int South, int East, int North, string Height)[] parts)
    {
        var nodes = new Dictionary<long, Node>();
        var ways = new Dictionary<long, Way>();
        void Box(int west, int south, int east, int north, params Tag[] own)
        {
            long first = nodes.Count + 1;
            foreach ((int x, int y) in new[] { (west, south), (east, south), (east, north), (west, north) })
            {
                long id = nodes.Count + 1;
                nodes[id] = new Node { Id = id, Latitude = 48 + (y * 1e-5), Longitude = 9 + (x * 1e-5) };
            }

            long way = ways.Count + 1;
            ways[way] = new Way
            {
                Id = way, Nodes = [first, first + 1, first + 2, first + 3, first], Tags = new TagsCollection(own),
            };
        }

        Box(0, 0, 100, 100, [new Tag("building", "yes"), .. tags.Select(t => new Tag(t.Key, t.Value))]);
        foreach ((int west, int south, int east, int north, string height) in parts)
        {
            Box(west, south, east, north, new Tag("building:part", "yes"), new Tag("height", height));
        }

        MapData data = OsmFeatures.Read(nodes, ways, [], null, new NoticeCounts());
        return Assert.Single(data.Buildings);
    }

    private static MapBuilding? Outline(MapBuilding building) =>
        building.Parts.SingleOrDefault(p => p.Id == building.Id);

    [Fact]
    public void ASmallTowerLeavesTheBuildingStanding()
    {
        MapBuilding building = Read([("building:levels", "3")], (10, 10, 20, 20, "20"));

        Assert.Equal(2, building.Parts.Length);
        Assert.Equal(3, Outline(building)!.Levels);
    }

    [Fact]
    public void PartsThatCoverTheOutlineStandForIt()
    {
        MapBuilding building = Read([], (0, 0, 50, 100, "9"), (50, 0, 95, 100, "12"));

        Assert.Equal(2, building.Parts.Length);
        Assert.Null(Outline(building));
    }

    // 60 % and 55 % of the area, of which 30 % lie in both.
    [Fact]
    public void WhereTwoPartsOverlapTheGroundCountsOnce()
    {
        MapBuilding building = Read([], (0, 0, 60, 100, "9"), (30, 0, 85, 100, "12"));

        Assert.NotNull(Outline(building));
        Assert.Equal(0.85, PartCover.Share(building.Area, building.Parts.Where(p => p.Id != building.Id)), 2);
    }

    [Theory]
    // The height of the tower: the levels count, or without them the estimate of 9 m for a large building.
    [InlineData("30", "3", null)]
    [InlineData("30", null, null)]
    // Below the estimate, and below the tower: the tag stays.
    [InlineData("8", null, 8.0)]
    [InlineData("20", "3", 20.0)]
    public void AHeightThatMayBeThatOfAPartIsNotGivenToTheOutline(string height, string? levels, double? kept)
    {
        (string, string)[] tags = levels is null
            ? [("height", height)] : [("height", height), ("building:levels", levels)];

        MapBuilding building = Read(tags, (10, 10, 20, 20, height == "20" ? "30" : height));

        Assert.Equal(kept, Outline(building)!.HeightMetres);
    }
}
