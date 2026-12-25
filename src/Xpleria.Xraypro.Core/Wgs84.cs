namespace Xpleria.Xraypro.Core;

/// <summary>The WGS 84 ellipsoid and the Earth-centred, Earth-fixed frame.</summary>
internal static class Wgs84
{
    public const double SemiMajorAxisMetres = 6378137.0;
    public const double Flattening = 1 / 298.257223563;
    public const double SemiMinorAxisMetres = SemiMajorAxisMetres * (1 - Flattening);
    public const double EccentricitySquared = Flattening * (2 - Flattening);

    public static double ToRadians(double degrees) => degrees * (Math.PI / 180);

    public static double ToDegrees(double radians) => radians * (180 / Math.PI);

    /// <summary>Longitude into -180 (inclusive) to 180.</summary>
    public static double NormalizeLongitude(double degrees)
    {
        double turned = Math.IEEERemainder(degrees, 360);
        return turned >= 180 ? turned - 360 : turned;
    }

    public static EarthCentred ToEarthCentred(double latitudeDegrees, double longitudeDegrees, double ellipsoidalHeightMetres)
    {
        (double sinLat, double cosLat) = Trigonometry.SinCos(ToRadians(latitudeDegrees));
        (double sinLon, double cosLon) = Trigonometry.SinCos(ToRadians(longitudeDegrees));
        double normal = SemiMajorAxisMetres / Math.Sqrt(1 - (EccentricitySquared * sinLat * sinLat));
        return new EarthCentred(
            (normal + ellipsoidalHeightMetres) * cosLat * cosLon,
            (normal + ellipsoidalHeightMetres) * cosLat * sinLon,
            ((normal * (1 - EccentricitySquared)) + ellipsoidalHeightMetres) * sinLat);
    }

    /// <summary>Fixed-point iteration on the latitude; it converges fast anywhere near the Earth's surface.</summary>
    public static (double LatitudeDegrees, double LongitudeDegrees, double EllipsoidalHeightMetres) ToGeodetic(EarthCentred point)
    {
        double p = Math.Sqrt((point.X * point.X) + (point.Y * point.Y));
        double latitude = Math.Atan2(point.Z, p * (1 - EccentricitySquared));
        for (int i = 0; i < 10; i++)
        {
            double sin = Math.Sin(latitude);
            double normal = SemiMajorAxisMetres / Math.Sqrt(1 - (EccentricitySquared * sin * sin));
            double next = Math.Atan2(point.Z + (EccentricitySquared * normal * sin), p);
            bool done = Math.Abs(next - latitude) < 1e-15;
            latitude = next;
            if (done)
            {
                break;
            }
        }

        (double sinLat, double cosLat) = Trigonometry.SinCos(latitude);

        // This form of the height stays well conditioned at the poles.
        double height = (p * cosLat) + (point.Z * sinLat)
            - (SemiMajorAxisMetres * Math.Sqrt(1 - (EccentricitySquared * sinLat * sinLat)));
        return (ToDegrees(latitude), NormalizeLongitude(ToDegrees(Math.Atan2(point.Y, point.X))), height);
    }
}

/// <summary>A point in the Earth-centred, Earth-fixed frame, in metres.</summary>
internal readonly record struct EarthCentred(double X, double Y, double Z);
