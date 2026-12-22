using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Rules;

// The lowest ground under a footprint: along the edges and inside, on whole metres of the frame.
internal static class Footprint
{
    public static double? Lowest(IReadOnlyList<PlanePoint> ring, Func<PlanePoint, double?> ground)
    {
        double? lowest = null;
        double west = double.MaxValue, south = double.MaxValue, east = double.MinValue, north = double.MinValue;

        void Take(double e, double n)
        {
            if (ground(new PlanePoint((float)e, (float)n)) is double height)
            {
                lowest = Math.Min(lowest ?? height, height);
            }
        }

        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            PlanePoint a = ring[j], b = ring[i];
            west = Math.Min(west, b.EastMetres);
            south = Math.Min(south, b.NorthMetres);
            east = Math.Max(east, b.EastMetres);
            north = Math.Max(north, b.NorthMetres);
            double dx = (double)b.EastMetres - a.EastMetres, dy = (double)b.NorthMetres - a.NorthMetres;
            int steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((dx * dx) + (dy * dy))));
            for (int k = 1; k <= steps; k++)
            {
                Take(a.EastMetres + (dx * k / steps), a.NorthMetres + (dy * k / steps));
            }
        }

        for (double n = Math.Ceiling(south); n <= north; n++)
        {
            for (double e = Math.Ceiling(west); e <= east; e++)
            {
                if (Contains(ring, e, n))
                {
                    Take(e, n);
                }
            }
        }

        return lowest;
    }

    // Two edges that are no neighbours cross each other.
    public static bool CrossesItself(IReadOnlyList<PlanePoint> ring)
    {
        int count = ring.Count;
        int[] order = [.. Enumerable.Range(0, count).OrderBy(i => Math.Min(ring[i].EastMetres, ring[(i + 1) % count].EastMetres))];
        for (int a = 0; a < count; a++)
        {
            int i = order[a];
            float right = Math.Max(ring[i].EastMetres, ring[(i + 1) % count].EastMetres);
            for (int b = a + 1; b < count; b++)
            {
                int j = order[b];
                if (Math.Min(ring[j].EastMetres, ring[(j + 1) % count].EastMetres) > right)
                {
                    break;
                }

                if (j != (i + 1) % count && i != (j + 1) % count
                    && Cross(ring[i], ring[(i + 1) % count], ring[j]) * Cross(ring[i], ring[(i + 1) % count], ring[(j + 1) % count]) < 0
                    && Cross(ring[j], ring[(j + 1) % count], ring[i]) * Cross(ring[j], ring[(j + 1) % count], ring[(i + 1) % count]) < 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static double Cross(PlanePoint a, PlanePoint b, PlanePoint c) =>
        (((double)b.EastMetres - a.EastMetres) * ((double)c.NorthMetres - a.NorthMetres))
        - (((double)b.NorthMetres - a.NorthMetres) * ((double)c.EastMetres - a.EastMetres));

    public static bool Contains(IReadOnlyList<PlanePoint> ring, double east, double north)
    {
        bool inside = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            PlanePoint a = ring[i], b = ring[j];
            if ((a.NorthMetres > north) != (b.NorthMetres > north)
                && east < (((double)b.EastMetres - a.EastMetres) * (north - a.NorthMetres) / (b.NorthMetres - a.NorthMetres))
                    + a.EastMetres)
            {
                inside = !inside;
            }
        }

        return inside;
    }
}
