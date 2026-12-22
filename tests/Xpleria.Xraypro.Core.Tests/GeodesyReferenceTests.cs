using System;
using Xunit;

namespace Xpleria.Xraypro.Core.Tests;

public sealed class GeodesyReferenceTests
{
    private const double Radius = 6378137.0;
    private const double Radians = Math.PI / 180.0;

    // PROJ GIGS 5201, EPSG no-grid, and GeographicLib CartConvert examples.
    // GIGS publishes longitude first; these rows deliberately store latitude first.
    public static TheoryData<double, double, double, double, double, double, double, double> EcefCases => new()
    {
        { 80, 150, 1214.137, -962479.5924, 555687.8517, 6260738.6526, 0.01, 0.01 },
        { -30, -60, -526.476, 2763900.3489, -4787215.8313, -3170110.4974, 0.01, 0.01 },
        { 70.00490733, -179.99706624, -223.6178, -2187336.719, -112, 5971017.093, 0.01, 0.01 },
        { 0, 0, 0, 6378137, 0, 0, 0.01, 0.01 },
        { 55, 12, 10, 3586475.2672, 762328.8513, 5201391.7147, 0.0001, 0.0001 },
        // CartConvert prints XYZ to 0.01 m: half a unit per axis, or sqrt(3)*0.005 m
        // for the possible 3D rounding error, applies in both directions.
        { 33.3, 44.4, 6000, 3816209.60, 3737108.55, 3485109.57, 0.008661, 0.008661 },
    };

    [Theory]
    [MemberData(nameof(EcefCases))]
    public void GeographicToEcef(double lat, double lon, double height, double x, double y, double z, double forwardTolerance, double reverseTolerance)
    {
        _ = reverseTolerance;
        EarthCentred actual = Wgs84.ToEarthCentred(lat, lon, height);
        Near(actual.X, x, forwardTolerance);
        Near(actual.Y, y, forwardTolerance);
        Near(actual.Z, z, forwardTolerance);
    }

    [Theory]
    [MemberData(nameof(EcefCases))]
    public void EcefToGeographic(double lat, double lon, double height, double x, double y, double z, double forwardTolerance, double reverseTolerance)
    {
        _ = forwardTolerance;
        var actual = Wgs84.ToGeodetic(new EarthCentred(x, y, z));
        GeographicNear(actual.LatitudeDegrees, actual.LongitudeDegrees, lat, lon, reverseTolerance);
        Near(actual.EllipsoidalHeightMetres, height, reverseTolerance);
    }

    [Fact]
    public void IogpTopocentricBothDirections()
    {
        // IOGP 373-7-2 section 4.1.2: printed point and ENU are millimetre-rounded;
        // 0.0015 m per axis allows the combined rounding in the orthogonal rotation.
        EarthCentred origin = Wgs84.ToEarthCentred(55, 5, 200);
        Near(origin.X, 3652755.3058, 0.00005);
        Near(origin.Y, 319574.6799, 0.00005);
        Near(origin.Z, 5201547.3536, 0.00005);
        var frame = new LocalFrame(new GeoPosition(55, 5, 200, VerticalReference.MeanSeaLevel));
        var point = new EarthCentred(3771793.968, 140253.342, 5124304.349);
        var expected = new LocalPoint(-189013.869, -128642.040, -4220.171);
        LocalPoint local = frame.FromEarthCentred(point);
        Near(local.EastMetres, expected.EastMetres, 0.0015);
        Near(local.NorthMetres, expected.NorthMetres, 0.0015);
        Near(local.UpMetres, expected.UpMetres, 0.0015);
        EarthCentred reverse = frame.ToEarthCentred(expected);
        Near(reverse.X, point.X, 0.0015);
        Near(reverse.Y, point.Y, 0.0015);
        Near(reverse.Z, point.Z, 0.0015);
    }

    // GeographicLib Python 2.1 test_geodesic.py, first three lines.
    public static TheoryData<double, double, double, double, double, double, double> Lines => new()
    {
        { 35.60777, -139.44815, -11.17491, -69.95921, 111.098748429560326, 129.289270889708762, 8935244.5604818305 },
        { 55.52454, 106.05087, 77.03196, 197.18234, 22.020059880982801, 109.112041110671519, 4105086.1713924406 },
        { -21.97856, 142.59065, 41.84138, 98.56635, -32.44456876433189, -41.84359951440466, 8394328.894657671 },
    };

    [Theory]
    [MemberData(nameof(Lines))]
    public void InverseMatchesGeographicLib(double lat1, double lon1, double lat2, double lon2, double azi1, double azi2, double distance)
    {
        GroundPath result = Geodesy.Between(new GeoPoint(lat1, lon1), new GeoPoint(lat2, lon2));
        Near(result.DistanceMetres, distance, 0.001);
        AngleNear(result.StartAzimuthDegrees, azi1, distance, 0.001);
        AngleNear(result.EndAzimuthDegrees, azi2, distance, 0.001);
    }

    [Theory]
    [MemberData(nameof(Lines))]
    public void DirectMatchesGeographicLib(double lat1, double lon1, double lat2, double lon2, double azi1, double azi2, double distance)
    {
        GroundDestination result = Geodesy.From(new GeoPoint(lat1, lon1), azi1, distance);
        GeographicNear(result.Point.LatitudeDegrees, result.Point.LongitudeDegrees, lat2, lon2, 0.001);
        Assert.InRange(result.Point.LongitudeDegrees, -180, 180);
        AngleNear(result.EndAzimuthDegrees, azi2, distance, 0.001);
    }

    [Fact]
    public void TangentPlaneAndRoundTrip()
    {
        // At 45 degrees north, northward curvature gives approximately 785 m sag.
        var origin = new GeoPosition(45, 0, 0, VerticalReference.MeanSeaLevel);
        var frame = new LocalFrame(origin);
        GeoPoint destination = Geodesy.From(new GeoPoint(45, 0), 0, 100000).Point;
        var position = new GeoPosition(destination.LatitudeDegrees, destination.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel);
        LocalPoint local = frame.ToLocal(position);
        Near(local.UpMetres, -785, 1);
        GeoPosition back = frame.ToGeographic(local);
        GeographicNear(back.LatitudeDegrees, back.LongitudeDegrees, position.LatitudeDegrees, position.LongitudeDegrees, 0.001);
        Near(back.HeightMetres, 0, 0.001);
    }

    [Fact]
    public void IdenticalPointsHaveZeroDistance() => Assert.Equal(0, Geodesy.Between(new GeoPoint(12, 34), new GeoPoint(12, 34)).DistanceMetres);

    [Fact]
    public void EllipsoidReferenceIsRefusedForBothParameters()
    {
        var invalid = new GeoPosition(0, 0, 0, VerticalReference.Ellipsoid);
        var valid = new GeoPosition(0, 0, 0, VerticalReference.MeanSeaLevel);
        Assert.Equal("origin", Assert.Throws<InvalidRequestException>(() => new LocalFrame(invalid)).Field);
        var frame = new LocalFrame(valid);
        Assert.Equal("position", Assert.Throws<InvalidRequestException>(() => frame.ToLocal(invalid)).Field);
        Assert.Equal(new LocalPoint(0, 0, 0), frame.ToLocal(valid));
    }

    [Fact]
    public void InvalidInputsAndAntipodesAreRefused()
    {
        var good = new GeoPoint(0, 0);
        Assert.Equal("from", Assert.Throws<InvalidRequestException>(() => Geodesy.Between(new GeoPoint(91, 0), good)).Field);
        Assert.Equal("to", Assert.Throws<InvalidRequestException>(() => Geodesy.Between(good, new GeoPoint(double.NaN, 0))).Field);
        Assert.Equal("azimuthDegrees", Assert.Throws<InvalidRequestException>(() => Geodesy.From(good, double.NaN, 1)).Field);
        Assert.Equal("distanceMetres", Assert.Throws<InvalidRequestException>(() => Geodesy.From(good, 0, -1)).Field);
        Assert.Equal("to", Assert.Throws<InvalidRequestException>(() => Geodesy.Between(good, new GeoPoint(0.5, 179.7))).Field);
        Assert.True(Geodesy.Between(good, new GeoPoint(0, 1)).DistanceMetres > 0);
    }

    [Fact]
    public void AntimeridianTakesShortEquatorialArc()
    {
        GroundPath result = Geodesy.Between(new GeoPoint(0, 179), new GeoPoint(0, -179));
        // Equatorial arc length is radius times the two-degree central angle.
        Near(result.DistanceMetres, Radius * 2 * Radians, 0.001);
        AngleNear(result.StartAzimuthDegrees, 90, result.DistanceMetres, 0.001);
        AngleNear(result.EndAzimuthDegrees, 90, result.DistanceMetres, 0.001);
    }

    [Fact]
    public void SwappedGigsCoordinatesDoNotMatchReference()
    {
        EarthCentred wrong = Wgs84.ToEarthCentred(-60, -30, -526.476);
        Assert.True(Math.Abs(wrong.X - 2763900.3489) > 0.01);
    }

    private static void Near(double actual, double expected, double tolerance) =>
        Assert.True(double.IsFinite(actual) && Math.Abs(actual - expected) <= tolerance,
            $"Expected {expected:R} +/- {tolerance:R}; got {actual:R} (difference {actual - expected:R}).");

    private static void GeographicNear(double lat, double lon, double expectedLat, double expectedLon, double tolerance)
    {
        Near((lat - expectedLat) * Radians * Radius, 0, tolerance);
        Near(Math.IEEERemainder(lon - expectedLon, 360) * Radians * Radius * Math.Cos(expectedLat * Radians), 0, tolerance);
    }

    private static void AngleNear(double actual, double expected, double distance, double tolerance) =>
        Near(Math.IEEERemainder(actual - expected, 360) * Radians * distance, 0, tolerance);
}
