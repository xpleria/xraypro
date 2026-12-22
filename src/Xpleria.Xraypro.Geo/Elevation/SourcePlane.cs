using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>Converts between geographic places and the X and Y of a source.</summary>
internal sealed class SourcePlane
{
    // Length of a degree on a sphere of the mean earth radius.
    internal const double MetresPerDegree = 111_195;

    private readonly TransverseMercator? _utm;

    internal SourcePlane(ElevationCrs crs) =>
        _utm = crs.UtmZone == 0 ? null : TransverseMercator.Wgs84Utm(crs.UtmZone, crs.IsNorth);

    /// <summary>True if X is a longitude.</summary>
    internal bool IsDegrees => _utm is null;

    /// <summary>X, moved by whole turns to within half a turn of the other value if X is a longitude.</summary>
    internal double Near(double x, double other) => IsDegrees ? x + (360 * Math.Round((other - x) / 360)) : x;

    internal (double X, double Y) ToSource(GeoPoint point)
    {
        if (_utm is null)
        {
            return (point.LongitudeDegrees, point.LatitudeDegrees);
        }

        (double east, double north) = _utm.Forward(point.LatitudeDegrees, point.LongitudeDegrees);
        return (east, north);
    }

    internal GeoPoint ToGeographic(double x, double y)
    {
        if (_utm is null)
        {
            return new GeoPoint(Math.Clamp(y, -90, 90), x >= 180 ? x - 360 : x < -180 ? x + 360 : x);
        }

        (double latitude, double longitude) = _utm.Inverse(x, y);
        return new GeoPoint(latitude, longitude);
    }

    /// <summary>Metres in one unit of X and of Y at the height Y.</summary>
    internal (double X, double Y) MetresPerUnit(double y) => _utm is null
        ? (MetresPerDegree * Math.Max(Math.Cos(Wgs84Radians(y)), 1e-6), MetresPerDegree)
        : (1, 1);

    /// <summary>
    /// X and Y bounds of geographic bounds. Longitudes run on from the western edge, so bounds
    /// across the 180 degree meridian stay in one piece.
    /// </summary>
    internal (double West, double South, double East, double North) Envelope(GeoBounds bounds)
    {
        double width = bounds.EastDegrees - bounds.WestDegrees;
        if (width < 0)
        {
            width += 360;
        }

        if (_utm is null)
        {
            return (bounds.WestDegrees, bounds.SouthDegrees, bounds.WestDegrees + width, bounds.NorthDegrees);
        }

        double west = double.MaxValue, south = double.MaxValue, east = double.MinValue, north = double.MinValue;
        for (int i = 0; i <= 8; i++)
        {
            for (int j = 0; j <= 8; j++)
            {
                (double x, double y) = ToSource(new GeoPoint(
                    bounds.SouthDegrees + ((bounds.NorthDegrees - bounds.SouthDegrees) * j / 8),
                    Angles(bounds.WestDegrees + (width * i / 8))));
                (west, south, east, north) =
                    (Math.Min(west, x), Math.Min(south, y), Math.Max(east, x), Math.Max(north, y));
            }
        }

        return (west, south, east, north);
    }

    /// <summary>Geographic bounds of a rectangle of the source.</summary>
    internal GeoBounds Bounds(double west, double south, double east, double north)
    {
        var points = new List<GeoPoint>(36);
        for (int i = 0; i <= 8; i++)
        {
            double x = west + ((east - west) * i / 8);
            double y = south + ((north - south) * i / 8);
            points.Add(ToGeographic(x, south));
            points.Add(ToGeographic(x, north));
            points.Add(ToGeographic(west, y));
            points.Add(ToGeographic(east, y));
        }

        return GeoBounds.From(points);
    }

    private static double Angles(double longitude) => Math.IEEERemainder(longitude, 360);

    private static double Wgs84Radians(double degrees) => degrees * Math.PI / 180;
}
