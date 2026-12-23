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
    // Without a farthest range a scan ends at the region's edge: the slant range to sea level there, in every direction.
    [Theory]
    [InlineData(100_000, 1)]
    [InlineData(400_000, 3)]
    [InlineData(1_000_000, 15)]
    public void AScanEndsAtTheSlantRangeOfTheRegionsEdge(double region, double tolerance)
    {
        var inputs = new ScanInputs
        {
            CentreDirectionDegrees = 0, DirectionReference = DirectionReference.TrueNorth,
            SectorAngleDegrees = 60, SectorBeamWidthDegrees = 10,
        };
        foreach (double latitude in new[] { 0.0, 48, 70 })
        {
            foreach (double height in new[] { 3_000.0, 12_000 })
            {
                var radar = new PlatformState(
                    new GeoPosition(latitude, 9, height, VerticalReference.MeanSeaLevel), null, null, DateTimeOffset.UnixEpoch)
                { RegionRadiusMetres = region };
                double range = RequestConvention.Default
                    .ToScan(inputs, new ScanDefaults(-1.5, null), radar).Value.Sector.MaximumRangeMetres;

                var frame = new LocalFrame(radar.Position);
                for (int azimuth = 0; azimuth < 360; azimuth += 45)
                {
                    GeoPoint edge = Geodesy.From(radar.Position.Point, azimuth, region).Point;
                    double expected = PolarPoint.Between(default, frame.ToLocal(new GeoPosition(
                        edge.LatitudeDegrees, edge.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel))).RangeMetres;
                    Assert.Equal(expected, range, tolerance);
                }
            }
        }
    }
}
