using OsmSharp;
using OsmSharp.Streams;
using OsmSharp.Tags;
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
        using (FileStream stream = File.Create(path))
        {
            var target = new PBFOsmStreamTarget(stream);
            target.Initialize();
            (double North, double East)[] corners = [(48, 9), (48, 9.001), (48.001, 9.001), (48.001, 9)];
            for (int i = 0; i < 4; i++)
            {
                target.AddNode(new Node { Id = i + 1, Latitude = corners[i].North, Longitude = corners[i].East, UserName = "u" });
            }

            var tags = new TagsCollection(new Tag("amenity", "parking"));
            if (key is not null)
            {
                tags.Add(new Tag(key, value!));
            }

            target.AddWay(new Way { Id = 1, Nodes = [1, 2, 3, 4, 1], Tags = tags });
            target.Flush();
            target.Close();
        }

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
