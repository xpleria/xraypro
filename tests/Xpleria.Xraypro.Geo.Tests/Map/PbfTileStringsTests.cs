using OsmSharp;
using OsmSharp.Streams;
using OsmSharp.Tags;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Tests.Map;

// A tile is written in blocks of 8,000 objects; a block without a tagged object used to have no strings.
public sealed class PbfTileStringsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private static readonly GeoBounds Bounds = new(48, 9, 48.002, 9.002);

    private static SourceDescriptor Source() => new(new DataCredit
    {
        SourceId = "map",
        AttributionText = "Test data",
        LicenceName = "test",
        LicenceUrl = new Uri("https://example.org/licence"),
        DatasetUrl = new Uri("https://example.org/data"),
        DatasetVersion = "1",
        Duties = LicenceDuties.Attribution,
    });

    private static Node Place(long id) => new()
    {
        Id = id, Latitude = 48.0005 + (id % 100 * 0.000001), Longitude = 9.0005 + (id / 100 % 500 * 0.000001),
    };

    private string Extract(IEnumerable<OsmGeo> objects)
    {
        string path = Path.Combine(_folder, "extract.osm.pbf");
        using FileStream stream = File.Create(path);
        var target = new PBFOsmStreamTarget(stream);
        target.Initialize();
        int written = 0;
        foreach (OsmGeo item in objects)
        {
            // The extract itself needs a string in every block too. An object that no tile takes brings it,
            // so that the objects under test reach the tiles without one.
            if (written++ % 7_000 == 0)
            {
                var filler = new TagsCollection(new Tag("source", "survey"));
                if (item is Node)
                {
                    Node extra = Place(item.Id!.Value - 1);
                    extra.Tags = filler;
                    target.AddNode(extra);
                }
                else if (item is Way)
                {
                    target.AddWay(new Way { Id = item.Id!.Value - 1, Nodes = [2, 4], Tags = filler });
                }
            }

            switch (item)
            {
                case Node node:
                    target.AddNode(node);
                    break;
                case Way way:
                    target.AddWay(way);
                    break;
                case Relation relation:
                    target.AddRelation(relation);
                    break;
            }
        }

        target.Flush();
        target.Close();
        return path;
    }

    // The ids are even; the odd ones are free for the objects that Extract adds.
    // 8,000 single trees, then 9,000 nodes of roads, which have no tags.
    private static IEnumerable<OsmGeo> ManyNodes()
    {
        for (long id = 1; id <= 17_000; id++)
        {
            Node node = Place(2 * id);
            node.Tags = id <= 8_000 ? new TagsCollection(new Tag("natural", "tree")) : null;
            yield return node;
        }

        for (int way = 0; way < 9; way++)
        {
            yield return new Way
            {
                Id = 2 * (way + 1),
                Nodes = [.. Enumerable.Range(0, 1_000).Select(i => 2 * (8_001L + (way * 1_000) + i))],
                Tags = new TagsCollection(new Tag("highway", "residential")),
            };
        }
    }

    // 8,000 roads, then 17,000 ways without tags that a relation holds.
    private static IEnumerable<OsmGeo> ManyWays()
    {
        yield return Place(2);
        yield return Place(4);
        for (long id = 1; id <= 25_000; id++)
        {
            yield return new Way
            {
                Id = 2 * id,
                Nodes = [2, 4],
                Tags = id <= 8_000 ? new TagsCollection(new Tag("highway", "residential")) : null,
            };
        }

        yield return new Relation
        {
            Id = 1,
            Members = [.. Enumerable.Range(8_001, 17_000).Select(id => new RelationMember(2 * id, "", OsmGeoType.Way))],
            Tags = new TagsCollection(new Tag("type", "site"), new Tag("amenity", "school")),
        };
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ATileWithABlockWithoutTagsIsReadAgain(bool ways, bool cached)
    {
        var map = new PbfMapSource(
            Extract(ways ? ManyWays() : ManyNodes()), Source(), cached ? Path.Combine(_folder, "cache") : null);

        MapData data = await map.GetFeaturesAsync(Bounds, MapLayers.All, TestContext.Current.CancellationToken);

        Assert.Equal(ways ? 8_000 : 9, data.Ways.Length);
        Assert.Equal(ways ? 0 : 8_000, data.Points.Length);
        Assert.True(await map.ReadEveryTileAsync(TestContext.Current.CancellationToken) > 0);
    }

    [Fact]
    public async Task ADamagedTileIsNamedWithWhatToDo()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string cache = Path.Combine(_folder, "cache");
        string file = Extract(ManyNodes());
        await new PbfMapSource(file, Source(), cache).GetFeaturesAsync(Bounds, MapLayers.All, ct);
        foreach (string tile in Directory.GetFiles(cache, "t*.pbf", SearchOption.AllDirectories))
        {
            File.WriteAllBytes(tile, File.ReadAllBytes(tile)[..100]);
        }

        DataUnavailableException error = await Assert.ThrowsAsync<DataUnavailableException>(
            async () => await new PbfMapSource(file, Source(), cache).GetFeaturesAsync(Bounds, MapLayers.All, ct));

        Assert.Contains(".pbf", error.Message, StringComparison.Ordinal);
        Assert.Contains("delete the folder", error.Message, StringComparison.Ordinal);
    }
}
