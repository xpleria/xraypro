using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Tests.Map;

// A request for some layers builds only those; what it returns is what the full build returns for them.
public sealed class LayerSelectionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    [Theory]
    [InlineData(MapLayers.Buildings)]
    [InlineData(MapLayers.Roads)]
    [InlineData(MapLayers.Bridges)]
    [InlineData(MapLayers.Water)]
    [InlineData(MapLayers.LandCover)]
    [InlineData(MapLayers.Parking)]
    [InlineData(MapLayers.Trees)]
    [InlineData(MapLayers.WindPower)]
    [InlineData(MapLayers.Roads | MapLayers.Water)]
    public async Task SomeLayersAreTheSameAsOutOfAll(MapLayers layers)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var source = new PbfMapSource(Extract(), Source(), null);
        var bounds = new GeoBounds(47.99, 8.99, 48.02, 9.02);
        bool Has(MapLayers layer) => (layers & layer) != 0;

        MapData all = await source.GetFeaturesAsync(bounds, MapLayers.All, ct);
        MapData some = await source.GetFeaturesAsync(bounds, layers, ct);

        // Every kind is in the extract, so no comparison is of two empty lists by accident.
        Assert.Equal(2, all.Buildings.Length + all.Buildings.Sum(b => b.Parts.Length));
        Assert.Equal(4, all.Ways.Length);
        Assert.Single(all.BridgeOutlines);
        Assert.Equal(3, all.Areas.Length);
        Assert.Equal(2, all.Water.Length);
        Assert.Equal(2, all.Points.Length);
        Assert.Single(all.Coastlines);

        Assert.Equal(
            all.Buildings.Where(_ => Has(MapLayers.Buildings)).Select(b => (b.Id, b.Parts.Length)),
            some.Buildings.Select(b => (b.Id, b.Parts.Length)));
        Assert.Equal(
            all.Ways.Where(w => Has(w.Kind == MapWayKind.Waterway ? MapLayers.Water : MapLayers.Roads)
                || (w.Bridge && Has(MapLayers.Bridges))).Select(w => w.Id),
            some.Ways.Select(w => w.Id));
        Assert.Equal(
            all.BridgeOutlines.Where(_ => Has(MapLayers.Bridges)).Select(o => o.Id), some.BridgeOutlines.Select(o => o.Id));
        Assert.Equal(
            all.Areas.Where(a => Has(a.Kind == MapAreaKind.Parking ? MapLayers.Parking
                : a.Kind == MapAreaKind.Square ? MapLayers.Roads : MapLayers.LandCover)).Select(a => a.Id),
            some.Areas.Select(a => a.Id));
        Assert.Equal(all.Water.Where(_ => Has(MapLayers.Water)).Select(w => w.Id), some.Water.Select(w => w.Id));
        Assert.Equal(
            all.Points.Where(p => Has(p.Kind == MapPointKind.Tree ? MapLayers.Trees : MapLayers.WindPower))
                .Select(p => p.Id),
            some.Points.Select(p => p.Id));
        Assert.Equal(Has(MapLayers.Water) ? 1 : 0, some.Coastlines.Length);
    }

    private static SourceDescriptor Source() => new(new DataCredit
    {
        SourceId = "test-map",
        AttributionText = "Test data",
        LicenceName = "test",
        LicenceUrl = new Uri("https://example.org/licence"),
        DatasetUrl = new Uri("https://example.org/data"),
        DatasetVersion = "1",
        Duties = LicenceDuties.Attribution,
    });

    // One square or line of each kind, side by side; the lake is a relation of one outer way.
    private string Extract()
    {
        string path = Path.Combine(_folder, "layers.osm.pbf");
        var objects = new List<OsmObject>();
        var ways = new List<OsmWay>();
        long node = 0;
        int place = 0;

        void Add(bool closed, params OsmTag[] tags)
        {
            double east = 9.0 + (0.001 * place++);
            (double North, double East)[] corners = closed
                ? [(48.000, east), (48.000, east + 0.0008), (48.001, east + 0.0008), (48.001, east)]
                : [(48.000, east), (48.001, east + 0.0008)];
            var ids = new List<long>();
            foreach ((double north, double at) in corners)
            {
                objects.Add(new OsmNode(++node, north, at, OsmTags.None));
                ids.Add(node);
            }

            if (closed)
            {
                ids.Add(ids[0]);
            }

            ways.Add(new OsmWay(ways.Count + 1, [.. ids], new OsmTags(tags)));
        }

        Add(true, new OsmTag("building", "house"));
        Add(true, new OsmTag("building:part", "yes"));
        Add(false, new OsmTag("highway", "residential"));
        Add(false, new OsmTag("highway", "primary"), new OsmTag("bridge", "yes"));
        Add(false, new OsmTag("railway", "tram"));
        Add(false, new OsmTag("waterway", "stream"));
        Add(true, new OsmTag("amenity", "parking"));
        Add(true, new OsmTag("highway", "pedestrian"), new OsmTag("area", "yes"));
        Add(true, new OsmTag("landuse", "forest"));
        Add(true, new OsmTag("man_made", "bridge"));
        Add(true, new OsmTag("natural", "water"));
        Add(false, new OsmTag("natural", "coastline"));
        Add(true);
        foreach ((string key, string value) in new[] { ("natural", "tree"), ("man_made", "windmill") })
        {
            objects.Add(new OsmNode(++node, 48.005, 9.0 + (0.001 * place++), new OsmTags(new OsmTag(key, value))));
        }

        objects.AddRange(ways);
        objects.Add(new OsmRelation(
            1,
            [new OsmMember(OsmKind.Way, ways.Count, "outer")],
            new OsmTags(new OsmTag("type", "multipolygon"), new OsmTag("natural", "water"))));
        File.WriteAllBytes(path, PbfWriter.Write(objects));
        return path;
    }
}
