using System.Text.Json;

namespace Xpleria.Xraypro.Core.Tests;

public sealed class MergeListTests
{
    private static PlatformState Radar(double latitude = 50, double? region = null) => new(
        new GeoPosition(latitude, 9, 3000, VerticalReference.MeanSeaLevel), null, null, DateTimeOffset.UnixEpoch)
    { RegionRadiusMetres = region };

    private static void Refused(string field, SarInputs inputs, PlatformState radar) => Assert.Equal(
        field, Assert.Throws<InvalidRequestException>(() => RequestConvention.Default.ToSarArea(inputs, radar, 0)).Field);

    [Fact]
    public void ARefusedRectangleNamesWhatPlacedIt()
    {
        PlatformState radar = Radar(latitude: 84.95);
        Refused("CentrePoint", new SarInputs { CentrePoint = new(84.99, 9), SwathWidthMetres = 5000 }, radar);
        Refused("SlantRangeMetres", new SarInputs
        {
            SlantRangeMetres = 5400, SwathWidthMetres = 3000,
            CentreDirectionDegrees = 0, DirectionReference = DirectionReference.TrueNorth,
        }, radar);
        Refused("Polygon", new SarInputs
        {
            Polygon = new GeoQuad(new(84.98, 9), new(84.999, 9), new(84.999, 9.4), new(84.98, 9.4)),
            OrientationDegrees = 45,
        }, radar);
    }

    [Theory]
    [InlineData(0.0005)]
    [InlineData(1e300)]
    public void AnImpossibleSideNamesTheSide(double side)
    {
        var inputs = new SarInputs { CentrePoint = new(50, 9.1), SwathWidthMetres = side, AlongTrackLengthMetres = 500 };
        Refused("SwathWidthMetres", inputs, Radar());
        Refused("AlongTrackLengthMetres", inputs with { SwathWidthMetres = 500, AlongTrackLengthMetres = side }, Radar());
    }

    [Fact]
    public void TheSlantRangeOfAPolygonIsTheSameFirstAndInItsSeries()
    {
        // Uneven, so the centre of the rectangle lies well along the path from the polygon's own centre.
        var inputs = new SarInputs
        {
            Polygon = new GeoQuad(new(50.00, 9.10), new(50.005, 9.10), new(50.06, 9.12), new(50.00, 9.12)),
        };
        SarArea first = RequestConvention.Default.ToSarArea(inputs, Radar(), 0).Value;
        SarArea again = RequestConvention.Default.ToSarArea(inputs, first.Series).Value;
        Assert.True(Geodesy.Between(first.Centre, first.Series.Geometry.Anchor).DistanceMetres > 500);
        Assert.Equal(first.SlantRangeMetres, again.SlantRangeMetres, 6);
    }

    [Fact]
    public void AnAreaOutsideTheRegionIsRefused() => Refused(
        "CentrePoint", new SarInputs { CentrePoint = new(50, 9.1), SwathWidthMetres = 500 }, Radar(region: 6000));

    [Fact]
    public async Task AFixedSceneAnswersWithItsOwnFrame()
    {
        var origin = new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel);
        var frame = new LocalFrame(origin);
        Scene scene = Scene.Create(new SceneParts
        {
            Frame = frame,
            Terrain = GroundGrid.Create(new TerrainLayout(0, 0, 1, 2, 2), [0, 0, 0, 0], new VerticalDatum("test")),
            Credits = CreditSet.None,
        });
        var request = new SceneRequest
        {
            Frame = new LocalFrame(origin with { LatitudeDegrees = 51 }),
            RequestedArea = SceneFootprint.FromQuad(new(new(50, 9), new(50, 9.001), new(50.001, 9.001), new(50.001, 9))),
            LoadedArea = new GeoBounds(49, 8, 51, 10),
            SmallestDetailMetres = 1,
            Time = DateTimeOffset.UnixEpoch,
        };
        TerrainResult result = await new FixedSceneSource(scene).GetTerrainAsync(request, TestContext.Current.CancellationToken);
        Assert.Same(frame, result.Frame);
    }

    [Fact]
    public void APolygonSurvivesJsonAndABadOneIsRefused()
    {
        var quad = new GeoQuad(new(50, 9), new(50, 9.01), new(50.01, 9.01), new(50.01, 9));
        var inputs = new SarInputs { Polygon = quad };
        SarInputs read = JsonSerializer.Deserialize<SarInputs>(JsonSerializer.Serialize(inputs))!;
        Assert.Equal(quad.Corners.AsEnumerable(), read.Polygon!.Corners);

        string crossed = JsonSerializer.Serialize(new GeoPoint[] { new(50, 9), new(50.01, 9.01), new(50, 9.01), new(50.01, 9) });
        Assert.Equal("Corners", Assert.Throws<InvalidRequestException>(() => JsonSerializer.Deserialize<GeoQuad>(crossed)).Field);
    }
}
