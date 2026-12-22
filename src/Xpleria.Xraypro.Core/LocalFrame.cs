namespace Xpleria.Xraypro.Core;

/// <summary>A point in a <see cref="LocalFrame"/>: east, north and up from its origin, in metres.</summary>
/// <param name="EastMetres">East of the origin.</param>
/// <param name="NorthMetres">North of the origin.</param>
/// <param name="UpMetres">Above the tangent plane at the origin, not above the curved Earth.</param>
public readonly record struct LocalPoint(double EastMetres, double NorthMetres, double UpMetres);

/// <summary>
/// East, north and up around an origin. Positions are converted through the Earth-centred frame,
/// so the curvature of the Earth is part of the result.
/// </summary>
/// <remarks>
/// Heights are above mean sea level and are used as heights above the ellipsoid. All points of a
/// frame are shifted alike, which changes their places relative to each other very little.
/// </remarks>
public sealed class LocalFrame
{
    private readonly EarthCentred _origin;
    private readonly double _sinLat;
    private readonly double _cosLat;
    private readonly double _sinLon;
    private readonly double _cosLon;

    /// <summary>Creates a frame at an origin.</summary>
    /// <exception cref="InvalidRequestException">The origin is not a usable position.</exception>
    public LocalFrame(GeoPosition origin)
    {
        origin.Check(nameof(origin));
        Origin = origin;
        (_sinLat, _cosLat) = Math.SinCos(Wgs84.ToRadians(origin.LatitudeDegrees));
        (_sinLon, _cosLon) = Math.SinCos(Wgs84.ToRadians(origin.LongitudeDegrees));
        _origin = Wgs84.ToEarthCentred(origin.LatitudeDegrees, origin.LongitudeDegrees, origin.HeightMetres);
    }

    /// <summary>The origin.</summary>
    public GeoPosition Origin { get; }

    /// <summary>Converts a geographic position into the frame.</summary>
    /// <exception cref="InvalidRequestException">The position is not usable.</exception>
    public LocalPoint ToLocal(GeoPosition position)
    {
        position.Check(nameof(position));
        return FromEarthCentred(
            Wgs84.ToEarthCentred(position.LatitudeDegrees, position.LongitudeDegrees, position.HeightMetres));
    }

    /// <summary>Converts a point of the frame into a geographic position.</summary>
    public GeoPosition ToGeographic(LocalPoint point)
    {
        (double latitude, double longitude, double height) = Wgs84.ToGeodetic(ToEarthCentred(point));
        return new GeoPosition(latitude, longitude, height, VerticalReference.MeanSeaLevel);
    }

    internal LocalPoint FromEarthCentred(EarthCentred point)
    {
        double x = point.X - _origin.X;
        double y = point.Y - _origin.Y;
        double z = point.Z - _origin.Z;
        return new LocalPoint(
            (-_sinLon * x) + (_cosLon * y),
            (-_sinLat * _cosLon * x) - (_sinLat * _sinLon * y) + (_cosLat * z),
            (_cosLat * _cosLon * x) + (_cosLat * _sinLon * y) + (_sinLat * z));
    }

    internal EarthCentred ToEarthCentred(LocalPoint point)
    {
        (double east, double north, double up) = point;
        return new EarthCentred(
            _origin.X - (_sinLon * east) - (_sinLat * _cosLon * north) + (_cosLat * _cosLon * up),
            _origin.Y + (_cosLon * east) - (_sinLat * _sinLon * north) + (_cosLat * _sinLon * up),
            _origin.Z + (_cosLat * north) + (_sinLat * up));
    }

}
