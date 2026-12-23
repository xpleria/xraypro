using System.Text.Json;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Tests;

/// <summary>What a backend sends to a web page beside the picture.</summary>
public sealed class ImageJsonTests
{
    private static async Task<(SarRequest Request, SarImage Image)> Make()
    {
        var target = new GeoPoint(50, 9);
        GeoPoint below = Geodesy.From(target, 270, 3000).Point;
        var radar = new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
            new Velocity(100, 0, 0), 90, DateTimeOffset.UnixEpoch);
        var parts = new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)),
            Terrain = GroundGrid.Create(new TerrainLayout(-500, -500, 500, 3, 3), new float[9], new VerticalDatum("test")),
            Credits = new CreditSet([new DataCredit
            {
                SourceId = "ground", AttributionText = "© Müller", LicenceName = "Test licence", DatasetVersion = "1",
                LicenceUrl = new Uri("https://example.org/licence"),
                Duties = LicenceDuties.Attribution,
            }]),
        };
        var request = new SarRequest
        {
            Area = RequestConvention.Default.ToSarArea(
                new SarInputs { CentrePoint = target, SwathWidthMetres = 40 }, radar, 0).Value,
            PixelSpacingMetres = 1, MeasurementSeed = ulong.MaxValue,
        };
        SarImage image = await new SarImager(new FixedSceneSource(Scene.Create(parts)))
            .RenderAsync(request, TestContext.Current.CancellationToken);
        return (request, image);
    }

    [Fact]
    public async Task TheInfoOfAnImageComesBackUnchanged()
    {
        (_, SarImage image) = await Make();
        string json = JsonSerializer.Serialize(image.Info);
        ProductInfo read = JsonSerializer.Deserialize<ProductInfo>(json)!;
        Assert.Equal(json, JsonSerializer.Serialize(read));
        Assert.Equal(image.Info.Seeds, read.Seeds);
        Assert.Contains(read.Seeds, seed => seed.Value == ulong.MaxValue);
        Assert.Equal(image.Info.Credits.ToDisplayText(), read.Credits.ToDisplayText());
        Assert.Equal(image.Info.Radar, read.Radar);
        Assert.NotEmpty(read.Notices);
        Assert.Equal(image.Info.Notices, read.Notices);
        Assert.Equal(image.Info.Profiles, read.Profiles);
    }

    [Fact]
    public async Task TheGridTellsWhereThePictureLies()
    {
        (_, SarImage image) = await Make();
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(image.Grid));
        JsonElement grid = json.RootElement;
        Assert.Equal(image.Grid.Rows, grid.GetProperty("Rows").GetInt32());
        Assert.Equal(image.Grid.Columns, grid.GetProperty("Columns").GetInt32());
        Assert.Equal(1, grid.GetProperty("PixelSpacingMetres").GetDouble());
        Assert.Equal(image.Grid.OrientationDegrees, grid.GetProperty("OrientationDegrees").GetDouble());
        Assert.Equal(image.Grid.Corners.Corners, grid.GetProperty("Corners").Deserialize<GeoQuad>()!.Corners);
    }

    [Fact]
    public async Task TheSeedOfARequestIsText()
    {
        (SarRequest request, _) = await Make();
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(request));
        JsonElement seed = json.RootElement.GetProperty(nameof(SarRequest.MeasurementSeed));
        Assert.Equal(JsonValueKind.String, seed.ValueKind);
        Assert.Equal(ulong.MaxValue, ulong.Parse(seed.GetString()!, System.Globalization.CultureInfo.InvariantCulture));
    }
}
