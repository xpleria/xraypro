namespace Xpleria.Xraypro.Core;

/// <summary>The shortest way on the ellipsoid from one point to another.</summary>
/// <param name="DistanceMetres">Length on the ground.</param>
/// <param name="StartAzimuthDegrees">Direction at the start, clockwise from true north, 0 to 360.</param>
/// <param name="EndAzimuthDegrees">Forward direction on arrival, not the way back.</param>
public readonly record struct GroundPath(double DistanceMetres, double StartAzimuthDegrees, double EndAzimuthDegrees);

/// <summary>The far end of a way of a given direction and length.</summary>
/// <param name="Point">Where the way ends; longitude from -180 to 180.</param>
/// <param name="EndAzimuthDegrees">Forward direction on arrival.</param>
public readonly record struct GroundDestination(GeoPoint Point, double EndAzimuthDegrees);

/// <summary>
/// Distances and directions on the ground of the WGS 84 ellipsoid, after T. Vincenty, "Direct and inverse
/// solutions of geodesics on the ellipsoid with application of nested equations", Survey Review 23 (1975).
/// </summary>
public static class Geodesy
{
    /// <summary>Radius of curvature of the ellipsoid at a point in a direction (Euler).</summary>
    /// <exception cref="InvalidRequestException">The point or the direction is not usable.</exception>
    public static double RadiusOfCurvatureMetres(GeoPoint point, double azimuthDegrees)
    {
        point.Check(nameof(point));
        Require.Finite(azimuthDegrees, nameof(azimuthDegrees));
        double sin = Math.Sin(Wgs84.ToRadians(point.LatitudeDegrees));
        double w = 1 - (Wgs84.EccentricitySquared * sin * sin);
        double prime = Wgs84.SemiMajorAxisMetres / Math.Sqrt(w);
        double meridian = prime * (1 - Wgs84.EccentricitySquared) / w;
        (double sinA, double cosA) = Trigonometry.SinCos(Wgs84.ToRadians(azimuthDegrees));
        return 1 / ((cosA * cosA / meridian) + (sinA * sinA / prime));
    }

    private const double F = Wgs84.Flattening;
    private const double A = Wgs84.SemiMajorAxisMetres;
    private const double B = Wgs84.SemiMinorAxisMetres;
    private const int MaxSteps = 200;
    private const double Tolerance = 1e-13;

    /// <summary>Distance and directions between two points.</summary>
    /// <exception cref="InvalidRequestException">
    /// A point is not usable, or the two lie so nearly opposite each other that no single way is found.
    /// </exception>
    public static GroundPath Between(GeoPoint from, GeoPoint to)
    {
        from.Check(nameof(from));
        to.Check(nameof(to));

        double l = Wgs84.ToRadians(Wgs84.NormalizeLongitude(to.LongitudeDegrees - from.LongitudeDegrees));
        (double sinU1, double cosU1) = Reduced(from.LatitudeDegrees);
        (double sinU2, double cosU2) = Reduced(to.LatitudeDegrees);

        double lambda = l;
        for (int step = 0; step < MaxSteps; step++)
        {
            (double sinL, double cosL) = Trigonometry.SinCos(lambda);
            double across = cosU2 * sinL;
            double along = (cosU1 * sinU2) - (sinU1 * cosU2 * cosL);
            double sinSigma = Math.Sqrt((across * across) + (along * along));
            double cosSigma = (sinU1 * sinU2) + (cosU1 * cosU2 * cosL);
            if (sinSigma == 0)
            {
                if (cosSigma > 0)
                {
                    return new GroundPath(0, 0, 0);
                }

                break;
            }

            double sigma = Math.Atan2(sinSigma, cosSigma);
            double sinAlpha = cosU1 * cosU2 * sinL / sinSigma;
            double cos2Alpha = 1 - (sinAlpha * sinAlpha);

            // On the equator cos2Alpha is 0 and the term has no effect.
            double cos2SigmaM = cos2Alpha == 0 ? 0 : cosSigma - (2 * sinU1 * sinU2 / cos2Alpha);
            double previous = lambda;
            lambda = l + LongitudeCorrection(sinAlpha, cos2Alpha, sigma, sinSigma, cosSigma, cos2SigmaM);
            if (Math.Abs(lambda) > Math.PI)
            {
                break;
            }

            if (Math.Abs(lambda - previous) <= Tolerance)
            {
                (double a, double b) = SeriesFactors(cos2Alpha);
                double distance = B * a * (sigma - SigmaCorrection(b, sinSigma, cosSigma, cos2SigmaM));
                (sinL, cosL) = Trigonometry.SinCos(lambda);
                return new GroundPath(
                    distance,
                    Azimuth(cosU2 * sinL, (cosU1 * sinU2) - (sinU1 * cosU2 * cosL)),
                    Azimuth(cosU1 * sinL, (cosU1 * sinU2 * cosL) - (sinU1 * cosU2)));
            }
        }

        throw new InvalidRequestException(nameof(to), "a point that is not nearly opposite the start is expected.");
    }

    /// <summary>The point reached from a start in a direction after a distance on the ground.</summary>
    /// <exception cref="InvalidRequestException">The start, direction or distance is not usable.</exception>
    public static GroundDestination From(GeoPoint start, double azimuthDegrees, double distanceMetres)
    {
        start.Check(nameof(start));
        if (!double.IsFinite(azimuthDegrees))
        {
            throw new InvalidRequestException(nameof(azimuthDegrees), "a finite number is expected.");
        }

        if (!double.IsFinite(distanceMetres) || distanceMetres < 0)
        {
            throw new InvalidRequestException(nameof(distanceMetres), "a finite distance of 0 or more is expected.");
        }

        (double sinU1, double cosU1) = Reduced(start.LatitudeDegrees);
        (double sinA1, double cosA1) = Trigonometry.SinCos(Wgs84.ToRadians(azimuthDegrees));
        double sigma1 = Math.Atan2(sinU1, cosU1 * cosA1);
        double sinAlpha = cosU1 * sinA1;
        double cos2Alpha = 1 - (sinAlpha * sinAlpha);
        (double a, double b) = SeriesFactors(cos2Alpha);

        double first = distanceMetres / (B * a);
        double sigma = first;
        double sinSigma = 0;
        double cosSigma = 1;
        double cos2SigmaM = 0;
        for (int step = 0; step < MaxSteps; step++)
        {
            cos2SigmaM = Math.Cos((2 * sigma1) + sigma);
            (sinSigma, cosSigma) = Trigonometry.SinCos(sigma);
            double previous = sigma;
            sigma = first + SigmaCorrection(b, sinSigma, cosSigma, cos2SigmaM);
            if (Math.Abs(sigma - previous) <= Tolerance)
            {
                break;
            }
        }

        cos2SigmaM = Math.Cos((2 * sigma1) + sigma);
        (sinSigma, cosSigma) = Trigonometry.SinCos(sigma);
        double across = (sinU1 * sinSigma) - (cosU1 * cosSigma * cosA1);
        double latitude = Math.Atan2(
            (sinU1 * cosSigma) + (cosU1 * sinSigma * cosA1),
            (1 - F) * Math.Sqrt((sinAlpha * sinAlpha) + (across * across)));
        double lambda = Math.Atan2(sinSigma * sinA1, (cosU1 * cosSigma) - (sinU1 * sinSigma * cosA1));
        double l = lambda - LongitudeCorrection(sinAlpha, cos2Alpha, sigma, sinSigma, cosSigma, cos2SigmaM);

        var point = new GeoPoint(
            Wgs84.ToDegrees(latitude),
            Wgs84.NormalizeLongitude(start.LongitudeDegrees + Wgs84.ToDegrees(l)));
        return new GroundDestination(point, Azimuth(sinAlpha, -across));
    }

    private static (double Sin, double Cos) Reduced(double latitudeDegrees) =>
        Trigonometry.SinCos(Math.Atan((1 - F) * Math.Tan(Wgs84.ToRadians(latitudeDegrees))));

    private static double Azimuth(double east, double north)
    {
        return Angles.NormalizeAzimuth(Wgs84.ToDegrees(Math.Atan2(east, north)));
    }

    private static (double A, double B) SeriesFactors(double cos2Alpha)
    {
        double u2 = cos2Alpha * ((A * A) - (B * B)) / (B * B);
        return (
            1 + (u2 / 16384 * (4096 + (u2 * (-768 + (u2 * (320 - (175 * u2))))))),
            u2 / 1024 * (256 + (u2 * (-128 + (u2 * (74 - (47 * u2)))))));
    }

    private static double SigmaCorrection(double b, double sinSigma, double cosSigma, double cos2SigmaM)
    {
        double squared = cos2SigmaM * cos2SigmaM;
        return b * sinSigma * (cos2SigmaM + (b / 4 * (
            (cosSigma * (-1 + (2 * squared)))
            - (b / 6 * cos2SigmaM * (-3 + (4 * sinSigma * sinSigma)) * (-3 + (4 * squared))))));
    }

    private static double LongitudeCorrection(
        double sinAlpha, double cos2Alpha, double sigma, double sinSigma, double cosSigma, double cos2SigmaM)
    {
        double c = F / 16 * cos2Alpha * (4 + (F * (4 - (3 * cos2Alpha))));
        return (1 - c) * F * sinAlpha
            * (sigma + (c * sinSigma * (cos2SigmaM + (c * cosSigma * (-1 + (2 * cos2SigmaM * cos2SigmaM))))));
    }
}
