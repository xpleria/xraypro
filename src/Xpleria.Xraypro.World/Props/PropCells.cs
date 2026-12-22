using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.World.Props;

// Fixed cells of 100 m on the Earth: bands of latitude, each divided into a whole number of columns.
internal static class PropCells
{
    public const double SizeMetres = 100;
    public const double MetresPerDegree = 111_320;
    public const double BandDegrees = SizeMetres / MetresPerDegree;

    // The longitude in [-180, 180).
    public static double Normalize(double longitude) => longitude - (360 * Math.Floor((longitude + 180) / 360));

    public static int Band(double latitude) => (int)Math.Floor((latitude + 90) / BandDegrees);

    public static double South(int band) => (band * BandDegrees) - 90;

    public static double MetresPerDegreeEast(double latitude) =>
        MetresPerDegree * Math.Max(0.01, Math.Cos(double.DegreesToRadians(latitude)));

    public static int Columns(int band) => Math.Max(
        1, (int)Math.Round(360 * MetresPerDegreeEast(South(band) + (BandDegrees / 2)) / SizeMetres));

    public static int Column(int band, double longitude)
    {
        int columns = Columns(band);
        return Modulo((int)Math.Floor((Normalize(longitude) + 180) / 360 * columns), columns);
    }

    public static int Modulo(int value, int by) => ((value % by) + by) % by;

    // The first column of a span of longitudes that runs eastwards, and how many columns it touches.
    public static (int First, int Count) Span(int band, double west, double width)
    {
        int columns = Columns(band), first = Column(band, west);
        double step = 360.0 / columns, inside = Normalize(west) + 180 - (first * step);
        double count = Math.Floor((Math.Max(0, inside) + Math.Max(0, width)) / step) + 1;
        return (first, count >= columns ? columns : (int)count);
    }
}
