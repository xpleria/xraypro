using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.World;

// The Earth cut into the home cells of targets: bands of latitude, each cut into a whole number of columns.
internal sealed class HomeCells
{
    private const double MetresPerDegree = 111_320;

    private readonly double _cellMetres;
    private readonly int _bands;

    public HomeCells(double cellMetres)
    {
        _cellMetres = cellMetres;
        _bands = Math.Max(1, (int)Math.Round(180 * MetresPerDegree / cellMetres));
        BandDegrees = 180.0 / _bands;
    }

    public double BandDegrees { get; }

    public int Columns(int band)
    {
        return Math.Max(1, (int)Math.Round(360 * MetresPerDegree * Cosine(band) / _cellMetres));
    }

    public double South(int band) => -90 + (band * BandDegrees);

    public double SquareKilometres(int band)
    {
        return BandDegrees * MetresPerDegree * (360.0 / Columns(band)) * MetresPerDegree * Cosine(band) / 1e6;
    }

    // Rounded, because counts are decided with it and the last bits of a cosine differ between systems.
    private double Cosine(int band) =>
        Math.Round(Math.Cos((South(band) + (BandDegrees / 2)) * Math.PI / 180) * 1e9) / 1e9;

    // The cells that can hold something that comes within a distance of the area, south to north.
    public IEnumerable<(int Band, int Column)> Near(GeoBounds area, double metres)
    {
        double margin = metres / MetresPerDegree * 1.01;
        double south = Math.Max(-90, area.SouthDegrees - margin), north = Math.Min(90, area.NorthDegrees + margin);
        double width = area.EastDegrees >= area.WestDegrees
            ? area.EastDegrees - area.WestDegrees
            : area.EastDegrees + 360 - area.WestDegrees;

        // A circle around a point of latitude p and angular radius r reaches asin(sin r / cos p) east and west.
        double farthest = Math.Max(Math.Abs(area.SouthDegrees), Math.Abs(area.NorthDegrees));
        double spread = Math.Sin(Math.Min(margin, 90) * Math.PI / 180) / Math.Cos(farthest * Math.PI / 180);
        double sideways = margin < 90 && spread < 1 ? Math.Asin(spread) * 180 / Math.PI * 1.01 : 360;

        int first = Math.Clamp((int)Math.Floor((south + 90) / BandDegrees), 0, _bands - 1);
        int last = Math.Clamp((int)Math.Floor((north + 90) / BandDegrees), 0, _bands - 1);
        for (int band = first; band <= last; band++)
        {
            int columns = Columns(band);
            double step = 360.0 / columns;
            double west = area.WestDegrees - sideways, span = width + (2 * sideways);
            int from = 0, count = columns;
            if (span < 360)
            {
                double turned = west + 180 - (360 * Math.Floor((west + 180) / 360));
                from = (int)Math.Floor(turned / step);
                count = Math.Min(columns, (int)Math.Floor((turned + span) / step) - from + 1);
            }

            for (int i = 0; i < count; i++)
            {
                yield return (band, (from + i) % columns);
            }
        }
    }
}
