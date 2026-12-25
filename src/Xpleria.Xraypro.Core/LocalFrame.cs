namespace Xpleria.Xraypro.Core;

/// <summary>A point in a <see cref="LocalFrame"/>: east, north and up from its origin, in metres.</summary>
/// <param name="EastMetres">East of the origin.</param>
/// <param name="NorthMetres">North of the origin.</param>
/// <param name="UpMetres">Above the tangent plane at the origin, not above the curved Earth.</param>
public readonly record struct LocalPoint(double EastMetres, double NorthMetres, double UpMetres);

/// <summary>A direction with a size, such as a velocity, along east, north and up of some place.</summary>
/// <param name="East">Towards east.</param>
/// <param name="North">Towards north.</param>
/// <param name="Up">Upwards.</param>
public readonly record struct LocalVector(double East, double North, double Up);

/// <summary>A velocity along east, north and up at the moving object's own position.</summary>
/// <param name="EastMetresPerSecond">Towards east.</param>
/// <param name="NorthMetresPerSecond">Towards north.</param>
/// <param name="UpMetresPerSecond">Climb rate.</param>
public readonly record struct Velocity(
    double EastMetresPerSecond, double NorthMetresPerSecond, double UpMetresPerSecond)
{
    /// <summary>The velocity as a vector, for conversion through a <see cref="LocalFrame"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalVector Vector => new(EastMetresPerSecond, NorthMetresPerSecond, UpMetresPerSecond);
}

/// <summary>An acceleration along east, north and up at the moving object's own position.</summary>
/// <param name="EastMetresPerSecondSquared">Towards east.</param>
/// <param name="NorthMetresPerSecondSquared">Towards north.</param>
/// <param name="UpMetresPerSecondSquared">Upwards.</param>
public readonly record struct Acceleration(
    double EastMetresPerSecondSquared, double NorthMetresPerSecondSquared, double UpMetresPerSecondSquared)
{
    /// <summary>The acceleration as a vector, for conversion through a <see cref="LocalFrame"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalVector Vector => new(EastMetresPerSecondSquared, NorthMetresPerSecondSquared, UpMetresPerSecondSquared);
}

/// <summary>Where a point is seen from another: the radar's own polar frame.</summary>
/// <param name="RangeMetres">Slant range.</param>
/// <param name="AzimuthDegrees">Clockwise from the frame's north, 0 to below 360.</param>
/// <param name="ElevationDegrees">Up from the frame's horizontal plane.</param>
public readonly record struct PolarPoint(double RangeMetres, double AzimuthDegrees, double ElevationDegrees)
{
    /// <summary>
    /// The target seen from the sensor, both in one frame. The angles are those of the frame's axes,
    /// so they are the sensor's own only in a frame whose origin lies at or below the sensor.
    /// </summary>
    public static PolarPoint Between(LocalPoint sensor, LocalPoint target)
    {
        double east = target.EastMetres - sensor.EastMetres;
        double north = target.NorthMetres - sensor.NorthMetres;
        double up = target.UpMetres - sensor.UpMetres;
        double flat = Math.Sqrt((east * east) + (north * north));
        return new PolarPoint(
            Math.Sqrt((flat * flat) + (up * up)),
            Angles.NormalizeAzimuth(Wgs84.ToDegrees(Math.Atan2(east, north))),
            Wgs84.ToDegrees(Math.Atan2(up, flat)));
    }
}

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
        (_sinLat, _cosLat) = Trigonometry.SinCos(Wgs84.ToRadians(origin.LatitudeDegrees));
        (_sinLon, _cosLon) = Trigonometry.SinCos(Wgs84.ToRadians(origin.LongitudeDegrees));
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
        if (!double.IsFinite(point.EastMetres) || !double.IsFinite(point.NorthMetres) || !double.IsFinite(point.UpMetres))
        {
            throw new InvalidRequestException(nameof(point), "finite numbers are expected.");
        }

        (double latitude, double longitude, double height) = Wgs84.ToGeodetic(ToEarthCentred(point));
        return new GeoPosition(latitude, longitude, height, VerticalReference.MeanSeaLevel);
    }

    /// <summary>Turns a vector given along east, north and up at a place into this frame's axes.</summary>
    /// <exception cref="InvalidRequestException">The place or the vector is not usable.</exception>
    public LocalVector ToLocalDirection(GeoPoint at, LocalVector vector)
    {
        LocalFrame there = AxesAt(at, vector);
        (double x, double y, double z) = there.Rotate(vector);
        return new LocalVector(
            (-_sinLon * x) + (_cosLon * y),
            (-_sinLat * _cosLon * x) - (_sinLat * _sinLon * y) + (_cosLat * z),
            (_cosLat * _cosLon * x) + (_cosLat * _sinLon * y) + (_sinLat * z));
    }

    /// <summary>Turns a vector given in this frame's axes into east, north and up at a place.</summary>
    /// <exception cref="InvalidRequestException">The place or the vector is not usable.</exception>
    public LocalVector ToGeographicDirection(GeoPoint at, LocalVector vector)
    {
        LocalFrame there = AxesAt(at, vector);
        (double x, double y, double z) = Rotate(vector);
        return new LocalVector(
            (-there._sinLon * x) + (there._cosLon * y),
            (-there._sinLat * there._cosLon * x) - (there._sinLat * there._sinLon * y) + (there._cosLat * z),
            (there._cosLat * there._cosLon * x) + (there._cosLat * there._sinLon * y) + (there._sinLat * z));
    }

    private static LocalFrame AxesAt(GeoPoint at, LocalVector vector)
    {
        at.Check(nameof(at));
        if (!double.IsFinite(vector.East) || !double.IsFinite(vector.North) || !double.IsFinite(vector.Up))
        {
            throw new InvalidRequestException(nameof(vector), "finite numbers are expected.");
        }

        return new LocalFrame(new GeoPosition(at.LatitudeDegrees, at.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
    }

    // The vector in Earth-centred axes.
    private (double X, double Y, double Z) Rotate(LocalVector v) => (
        (-_sinLon * v.East) - (_sinLat * _cosLon * v.North) + (_cosLat * _cosLon * v.Up),
        (_cosLon * v.East) - (_sinLat * _sinLon * v.North) + (_cosLat * _sinLon * v.Up),
        (_cosLat * v.North) + (_sinLat * v.Up));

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
