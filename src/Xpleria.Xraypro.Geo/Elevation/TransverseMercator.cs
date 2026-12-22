namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>Sixth-order Krüger transverse Mercator projection on an oblate ellipsoid.</summary>
/// <remarks>The series is intended for use near the central meridian; its accuracy degrades far from it.
/// Coefficients: Karney (2011), equations 35 and 36, https://arxiv.org/abs/1002.1417v3.</remarks>
internal sealed class TransverseMercator
{
    private const double Radians = Math.PI / 180;
    private readonly double eccentricity;
    private readonly double scaledRadius;
    private readonly double centralMeridian;
    private readonly double falseEasting;
    private readonly double falseNorthing;
    private readonly double originXi;
    private readonly double[] alpha;
    private readonly double[] beta;

    /// <summary>Creates a projection; angles are degrees and distances are metres.</summary>
    public TransverseMercator(double semiMajorAxis, double inverseFlattening, double centralMeridian,
        double latitudeOfOrigin, double scale, double falseEasting, double falseNorthing)
    {
        if (!double.IsFinite(semiMajorAxis) || semiMajorAxis <= 0 || double.IsNaN(inverseFlattening)
            || inverseFlattening <= 1 || double.IsNegativeInfinity(inverseFlattening)
            || !double.IsFinite(centralMeridian) || !double.IsFinite(latitudeOfOrigin)
            || Math.Abs(latitudeOfOrigin) > 90 || !double.IsFinite(scale) || scale <= 0
            || !double.IsFinite(falseEasting) || !double.IsFinite(falseNorthing))
        {
            throw new ArgumentOutOfRangeException(nameof(semiMajorAxis), "Invalid projection parameters.");
        }

        double f = 1 / inverseFlattening;
        double n = f / (2 - f);
        double n2 = n * n, n3 = n2 * n, n4 = n2 * n2, n5 = n4 * n, n6 = n3 * n3;
        eccentricity = Math.Sqrt(f * (2 - f));
        scaledRadius = scale * semiMajorAxis / (1 + n) * (1 + (n2 / 4) + (n4 / 64) + (n6 / 256));
        this.centralMeridian = Math.IEEERemainder(centralMeridian, 360);
        this.falseEasting = falseEasting;
        this.falseNorthing = falseNorthing;
        alpha =
        [
            (n / 2) - (2 * n2 / 3) + (5 * n3 / 16) + (41 * n4 / 180) - (127 * n5 / 288) + (7891 * n6 / 37800),
            (13 * n2 / 48) - (3 * n3 / 5) + (557 * n4 / 1440) + (281 * n5 / 630) - (1983433 * n6 / 1935360),
            (61 * n3 / 240) - (103 * n4 / 140) + (15061 * n5 / 26880) + (167603 * n6 / 181440),
            (49561 * n4 / 161280) - (179 * n5 / 168) + (6601661 * n6 / 7257600),
            (34729 * n5 / 80640) - (3418889 * n6 / 1995840),
            212378941 * n6 / 319334400,
        ];
        beta =
        [
            (n / 2) - (2 * n2 / 3) + (37 * n3 / 96) - (n4 / 360) - (81 * n5 / 512) + (96199 * n6 / 604800),
            (n2 / 48) + (n3 / 15) - (437 * n4 / 1440) + (46 * n5 / 105) - (1118711 * n6 / 3870720),
            (17 * n3 / 480) - (37 * n4 / 840) - (209 * n5 / 4480) + (5569 * n6 / 90720),
            (4397 * n4 / 161280) - (11 * n5 / 504) - (830251 * n6 / 7257600),
            (4583 * n5 / 161280) - (108847 * n6 / 3991680),
            20648693 * n6 / 638668800,
        ];
        originXi = ProjectRadians(latitudeOfOrigin * Radians, 0).Xi;
    }

    /// <summary>Creates a WGS 84 UTM zone in the requested hemisphere.</summary>
    public static TransverseMercator Wgs84Utm(int zone, bool north)
    {
        if (zone is < 1 or > 60)
        {
            throw new ArgumentOutOfRangeException(nameof(zone));
        }

        return new TransverseMercator(6378137, 298.257223563, (zone * 6) - 183, 0, 0.9996, 500000, north ? 0 : 10000000);
    }

    /// <summary>Projects latitude and longitude in degrees to easting and northing in metres.</summary>
    public (double Easting, double Northing) Forward(double latitude, double longitude)
    {
        if (!double.IsFinite(latitude) || Math.Abs(latitude) > 90 || !double.IsFinite(longitude))
        {
            throw new ArgumentOutOfRangeException(nameof(latitude), "Invalid geographic coordinate.");
        }

        double delta = Math.IEEERemainder(Math.IEEERemainder(longitude, 360) - centralMeridian, 360) * Radians;
        var (xi, eta) = ProjectRadians(latitude * Radians, delta);
        return (falseEasting + (scaledRadius * eta), falseNorthing + (scaledRadius * (xi - originXi)));
    }

    /// <summary>Unprojects easting and northing in metres to latitude and longitude in degrees.</summary>
    public (double Latitude, double Longitude) Inverse(double easting, double northing)
    {
        if (!double.IsFinite(easting) || !double.IsFinite(northing))
        {
            throw new ArgumentOutOfRangeException(nameof(easting), "Invalid projected coordinate.");
        }

        double xi = ((northing - falseNorthing) / scaledRadius) + originXi;
        double eta = (easting - falseEasting) / scaledRadius;
        double xiPrime = xi, etaPrime = eta;
        for (int j = 1; j <= 6; j++)
        {
            double angle = 2 * j * xi, hyperbolic = 2 * j * eta;
            xiPrime -= beta[j - 1] * Math.Sin(angle) * Math.Cosh(hyperbolic);
            etaPrime -= beta[j - 1] * Math.Cos(angle) * Math.Sinh(hyperbolic);
        }

        double sinhEta = Math.Sinh(etaPrime);
        double cosXi = Math.Cos(xiPrime);
        double chi = Math.Atan2(Math.Sin(xiPrime), Math.Sqrt((sinhEta * sinhEta) + (cosXi * cosXi)));
        double latitude = chi;
        if (Math.Abs(chi) < Math.PI / 2)
        {
            double psi = Math.Asinh(Math.Tan(chi));
            for (int i = 0; i < 15; i++)
            {
                double next = Math.Atan(Math.Sinh(psi + (eccentricity * Math.Atanh(eccentricity * Math.Sin(latitude)))));
                if (Math.Abs(next - latitude) < 1e-15)
                {
                    latitude = next;
                    break;
                }

                latitude = next;
            }
        }

        double longitude = Math.IEEERemainder(centralMeridian + (Math.Atan2(sinhEta, cosXi) / Radians), 360);
        return (latitude / Radians, longitude >= 180 ? longitude - 360 : longitude);
    }

    private (double Xi, double Eta) ProjectRadians(double latitude, double longitudeDifference)
    {
        double tau = Math.Tan(latitude);
        double sigma = Math.Sinh(eccentricity * Math.Atanh(eccentricity * Math.Sin(latitude)));
        double tauPrime = (tau * Math.Sqrt(1 + (sigma * sigma))) - (sigma * Math.Sqrt(1 + (tau * tau)));
        double cosLon = Math.Cos(longitudeDifference);
        double xiPrime = Math.Atan2(tauPrime, cosLon);
        double etaPrime = Math.Asinh(Math.Sin(longitudeDifference) / Math.Sqrt((tauPrime * tauPrime) + (cosLon * cosLon)));
        double xi = xiPrime, eta = etaPrime;
        for (int j = 1; j <= 6; j++)
        {
            double angle = 2 * j * xiPrime, hyperbolic = 2 * j * etaPrime;
            xi += alpha[j - 1] * Math.Sin(angle) * Math.Cosh(hyperbolic);
            eta += alpha[j - 1] * Math.Cos(angle) * Math.Sinh(hyperbolic);
        }

        return (xi, eta);
    }
}
