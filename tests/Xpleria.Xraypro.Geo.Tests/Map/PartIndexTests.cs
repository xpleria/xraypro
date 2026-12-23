using OsmSharp;
using OsmSharp.Tags;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Tests.Map;

public sealed class PartIndexTests
{
    // Rectangles on a coarse lattice, so that many overlap, share edges and hold the same parts. A rectangle
    // holds another exactly when its sides do.
    [Fact]
    public void PartsGoToTheFirstBuildingThatHoldsThemAsWithoutAnIndex()
    {
        var random = new Random(7);
        var nodes = new Dictionary<long, Node>();
        var ways = new Dictionary<long, Way>();
        var boxes = new List<(bool Part, int West, int South, int East, int North)>();
        for (int w = 0; w < 400; w++)
        {
            bool part = w % 2 == 1;
            int west = random.Next(20), south = random.Next(20), size = part ? 3 : 8;
            var box = (part, west, south, west + 1 + random.Next(size), south + 1 + random.Next(size));
            boxes.Add(box);
            long first = nodes.Count + 1;
            foreach ((int east, int north) in new[] { (box.Item2, box.Item3), (box.Item4, box.Item3), (box.Item4, box.Item5), (box.Item2, box.Item5) })
            {
                long id = nodes.Count + 1;
                nodes[id] = new Node { Id = id, Latitude = 48 + (north * 1e-4), Longitude = 9 + (east * 1e-4) };
            }

            ways[w + 1] = new Way
            {
                Id = w + 1,
                Nodes = [first, first + 1, first + 2, first + 3, first],
                Tags = new TagsCollection(new Tag(part ? "building:part" : "building", "yes")),
            };
        }

        // The buildings come in the order of their ids as text.
        var expected = new Dictionary<string, List<string>>();
        var taken = new HashSet<int>();
        foreach (int b in Enumerable.Range(0, 200).Select(i => 2 * i).OrderBy(i => $"osm:way/{i + 1}", StringComparer.Ordinal))
        {
            var (_, west, south, east, north) = boxes[b];
            int[] inside =
            [
                .. Enumerable.Range(0, boxes.Count).Where(p => boxes[p].Part && !taken.Contains(p)
                    && boxes[p].West >= west && boxes[p].East <= east && boxes[p].South >= south && boxes[p].North <= north),
            ];
            taken.UnionWith(inside);
            expected[$"osm:way/{b + 1}"] = [.. inside.Select(p => $"osm:way/{p + 1}").Order(StringComparer.Ordinal)];
        }

        MapData data = OsmFeatures.Read(nodes, ways, [], null, new NoticeCounts());

        foreach ((string building, List<string> parts) in expected)
        {
            Assert.Equal(parts, data.Buildings.Single(b => b.Id.Value == building).Parts.Select(p => p.Id.Value).Where(id => id != building));
        }

        Assert.NotEmpty(taken);
        Assert.Equal(200 + (200 - taken.Count), data.Buildings.Length);
    }
}
