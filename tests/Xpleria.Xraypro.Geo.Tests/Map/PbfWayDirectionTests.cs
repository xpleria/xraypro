using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Tests.Map;

public sealed class PbfWayDirectionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("xraypro-way-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    // Each way runs west to east across the tile border at longitude 9.
    private static readonly (string[] Tags, WayDirection Direction)[] Ways =
    [
        (["highway=residential"], WayDirection.Both),
        (["highway=residential", "oneway=yes"], WayDirection.Forward),
        (["highway=residential", "oneway=-1"], WayDirection.Backward),
        (["highway=motorway"], WayDirection.Forward),
        (["highway=motorway", "oneway=no"], WayDirection.Both),
        (["highway=motorway_link"], WayDirection.Both),
        (["highway=primary", "junction=roundabout"], WayDirection.Forward),
        (["highway=primary", "junction=roundabout", "oneway=no"], WayDirection.Both),
        (["highway=primary", "oneway=reversible"], WayDirection.Both),
    ];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheDirectionFollowsTheTagsAndTheOrderOfThePoints(bool cached)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var source = new PbfMapSource(Extract(), new SourceDescriptor(new DataCredit
        {
            SourceId = "test-map",
            AttributionText = "Test data",
            LicenceName = "test",
            LicenceUrl = new Uri("https://example.org/licence"),
            DatasetUrl = new Uri("https://example.org/data"),
            DatasetVersion = "1",
            Duties = LicenceDuties.Attribution,
        }), cached ? Path.Combine(_folder, "cache") : null);

        MapData data = await source.GetFeaturesAsync(new GeoBounds(47.99, 8.99, 48.02, 9.01), MapLayers.Roads, ct);

        Assert.Equal(Ways.Length, data.Ways.Length);
        for (int i = 0; i < Ways.Length; i++)
        {
            MapWay way = data.Ways.Single(w => w.Id.Value == FormattableString.Invariant($"osm:way/{i + 1}"));
            Assert.Equal(Ways[i].Direction, way.Direction);
            Assert.True(way.Line[0].LongitudeDegrees < way.Line[^1].LongitudeDegrees);
        }
    }

    private string Extract()
    {
        string path = Path.Combine(_folder, "extract.osm.pbf");
        var objects = new List<OsmObject>();
        for (int i = 0; i < Ways.Length; i++)
        {
            objects.Add(new OsmNode((2 * i) + 1, 48 + (i * 0.001), 8.999, OsmTags.None));
            objects.Add(new OsmNode((2 * i) + 2, 48 + (i * 0.001), 9.001, OsmTags.None));
        }

        for (int i = 0; i < Ways.Length; i++)
        {
            objects.Add(new OsmWay(
                i + 1,
                [(2 * i) + 1, (2 * i) + 2],
                new OsmTags([.. Ways[i].Tags.Select(t => new OsmTag(t.Split('=')[0], t.Split('=')[1]))])));
        }

        File.WriteAllBytes(path, PbfWriter.Write(objects));
        return path;
    }
}
