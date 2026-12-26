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

    private static OsmNode Place(long id, OsmTags? tags = null) => new(
        id, 48.0005 + (id % 100 * 0.000001), 9.0005 + (id / 100 % 500 * 0.000001), tags ?? OsmTags.None);

    private string Extract(IEnumerable<OsmObject> objects)
    {
        string path = Path.Combine(_folder, "extract.osm.pbf");
        var all = new List<OsmObject>();
        int written = 0;
        foreach (OsmObject item in objects)
        {
            // Every block of the extract gets an object with a tag that no tile takes, so that blocks without
            // any text come up in the tiles only.
            if (written++ % 7_000 == 0)
            {
                var filler = new OsmTags(new OsmTag("source", "survey"));
                if (item is OsmNode)
                {
                    all.Add(Place(item.Id - 1, filler));
                }
                else if (item is OsmWay)
                {
                    all.Add(new OsmWay(item.Id - 1, [2, 4], filler));
                }
            }

            all.Add(item);
        }

        File.WriteAllBytes(path, PbfWriter.Write(all));
        return path;
    }

    // The ids are even; the odd ones are free for the objects that Extract adds.
    // 8,000 single trees, then 9,000 nodes of roads, which have no tags.
    private static IEnumerable<OsmObject> ManyNodes()
    {
        for (long id = 1; id <= 17_000; id++)
        {
            yield return Place(2 * id, id <= 8_000 ? new OsmTags(new OsmTag("natural", "tree")) : null);
        }

        for (int way = 0; way < 9; way++)
        {
            yield return new OsmWay(
                2 * (way + 1),
                [.. Enumerable.Range(0, 1_000).Select(i => 2 * (8_001L + (way * 1_000) + i))],
                new OsmTags(new OsmTag("highway", "residential")));
        }
    }

    // 8,000 roads, then 17,000 ways without tags that a relation holds.
    private static IEnumerable<OsmObject> ManyWays()
    {
        yield return Place(2);
        yield return Place(4);
        for (long id = 1; id <= 25_000; id++)
        {
            yield return new OsmWay(
                2 * id,
                [2, 4],
                id <= 8_000 ? new OsmTags(new OsmTag("highway", "residential")) : OsmTags.None);
        }

        yield return new OsmRelation(
            1,
            [.. Enumerable.Range(8_001, 17_000).Select(id => new OsmMember(OsmKind.Way, 2 * id, ""))],
            new OsmTags(new OsmTag("type", "site"), new OsmTag("amenity", "school")));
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
