using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Tests.Map;

public sealed class ParkingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("parking", "surface", true)]
    [InlineData("parking", "street_side", true)]
    [InlineData("parking", "lane", true)]
    [InlineData("parking", "layby", true)]
    [InlineData("parking", "underground", false)]
    [InlineData("parking", "multi-storey", false)]
    [InlineData("parking", "rooftop", false)]
    [InlineData("parking", "carports", false)]
    [InlineData("parking", "garage_boxes", false)]
    [InlineData("parking", "sheds", false)]
    [InlineData("location", "underground", false)]
    [InlineData("layer", "-1", false)]
    [InlineData("layer", "1", true)]
    public async Task OnlyAnOpenCarParkAtGroundLevelIsOne(string? key, string? value, bool open)
    {
        string path = Path.Combine(_folder, "extract.osm.pbf");
        var objects = new List<OsmObject>();
        (double North, double East)[] corners = [(48, 9), (48, 9.001), (48.001, 9.001), (48.001, 9)];
        for (int i = 0; i < 4; i++)
        {
            objects.Add(new OsmNode(i + 1, corners[i].North, corners[i].East, OsmTags.None));
        }

        var tags = new List<OsmTag> { new("amenity", "parking") };
        if (key is not null)
        {
            tags.Add(new OsmTag(key, value!));
        }

        objects.Add(new OsmWay(1, [1, 2, 3, 4, 1], new OsmTags([.. tags])));
        File.WriteAllBytes(path, PbfWriter.Write(objects));

        var source = new SourceDescriptor(new DataCredit
        {
            SourceId = "map",
            AttributionText = "Test data",
            LicenceName = "test",
            LicenceUrl = new Uri("https://example.org/licence"),
            DatasetUrl = new Uri("https://example.org/data"),
            DatasetVersion = "1",
            Duties = LicenceDuties.Attribution,
        });

        MapData data = await new PbfMapSource(path, source).GetFeaturesAsync(
            new GeoBounds(47.999, 8.999, 48.002, 9.002), MapLayers.All, TestContext.Current.CancellationToken);

        Assert.Equal(open ? 1 : 0, data.Areas.Count(a => a.Kind == MapAreaKind.Parking));
    }
}
