namespace Xpleria.Xraypro.Core.Tests;

// The radar stands over 50 N, 9 E; one hundredth of a degree eastwards is 717 m there.
public sealed class RegionBorderTests
{
    private static PlatformState Radar(double region) => new(
        new GeoPosition(50, 9, 3000, VerticalReference.MeanSeaLevel), null, null, DateTimeOffset.UnixEpoch)
    { RegionRadiusMetres = region };

    private static readonly SarInputs Point = new() { CentrePoint = new(50, 9.1), SwathWidthMetres = 500 };

    private static readonly SarInputs Polygon = new()
    {
        Polygon = new GeoQuad(new(49.999, 9.09), new(49.999, 9.11), new(50.001, 9.11), new(50.001, 9.09)),
    };

    // The centre is 7,170 m away and inside the region; the far edge is not.
    [Fact]
    public void AnAreaOnlyPartlyOutsideTheRegionIsRefused()
    {
        foreach ((string field, SarInputs inputs) in new[] { ("CentrePoint", Point), ("Polygon", Polygon) })
        {
            InvalidRequestException refused = Assert.Throws<InvalidRequestException>(
                () => RequestConvention.Default.ToSarArea(inputs, Radar(7_300), 0));
            Assert.Equal(field, refused.Field);
            Assert.True(Radar(7_300).IsInRegion(RequestConvention.Default.ToSarArea(inputs, Radar(9_000), 0).Value.Centre));
        }
    }
}
