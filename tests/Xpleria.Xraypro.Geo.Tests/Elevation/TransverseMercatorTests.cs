using Xpleria.Xraypro.Geo.Elevation;

namespace Xpleria.Xraypro.Geo.Tests.Elevation;

public sealed class TransverseMercatorTests
{
    // GeographicLib GeoConvert documentation, March 2009, MIT/X11:
    // https://geographiclib.sourceforge.io/2009-03/utilities.html
    [Fact]
    public void GeographicLibUtmExample()
    {
        var projection = TransverseMercator.Wgs84Utm(38, true);
        var (east, north) = projection.Forward(33.3, 44.4);
        Assert.InRange(east, 444140.535, 444140.545);
        Assert.InRange(north, 3684706.355, 3684706.365);
        var (latitude, longitude) = projection.Inverse(east, north);
        Assert.Equal(33.3, latitude, 9);
        Assert.Equal(44.4, longitude, 9);
    }

    // EPSG method 9807, revision 2022-01-06, transcribing Guidance Note 7-2:
    // https://epsg.io/9807-method (EPSG terms of use, https://epsg.org/terms-of-use.html).
    [Fact]
    public void AiryBritishNationalGridWorkedExample()
    {
        var projection = new TransverseMercator(6377563.396, 299.32496, -2, 49, 0.9996013, 400000, -100000);
        var (east, north) = projection.Forward(50.5, 0.5);
        Assert.InRange(east, 577274.985, 577274.995);
        Assert.InRange(north, 69740.495, 69740.505);
        var (latitude, longitude) = projection.Inverse(577274.99, 69740.50);
        Assert.InRange(latitude, 50.5 - 0.0000001, 50.5 + 0.0000001);
        Assert.InRange(longitude, 0.5 - 0.0000001, 0.5 + 0.0000001);
    }

    [Theory]
    [InlineData(1, true, 10.0, 179.0)]
    [InlineData(60, false, -40.0, -179.0)]
    [InlineData(32, false, -79.9, 6.1)]
    [InlineData(38, true, 84.0, 44.0)]
    [InlineData(30, true, 0.0, -3.0)]
    public void RoundTripsAcrossZonesAndAntimeridian(int zone, bool north, double latitude, double longitude)
    {
        var projection = TransverseMercator.Wgs84Utm(zone, north);
        var (east, northing) = projection.Forward(latitude, longitude);
        var (actualLatitude, actualLongitude) = projection.Inverse(east, northing);
        Assert.Equal(latitude, actualLatitude, 9);
        Assert.Equal(longitude, actualLongitude, 9);
        var (wrappedEast, wrappedNorth) = projection.Forward(latitude, longitude + 360);
        Assert.Equal(east, wrappedEast, 6);
        Assert.Equal(northing, wrappedNorth, 6);
    }

    [Fact]
    public void RejectsInvalidZones()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TransverseMercator.Wgs84Utm(0, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => TransverseMercator.Wgs84Utm(61, false));
    }
}
