using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Rules;

// The lowest ground under a footprint: along the edges and inside, on whole metres of the frame.
internal static class Footprint
{
    public static double? Lowest(
        IReadOnlyList<PlanePoint> ring, IReadOnlyList<IReadOnlyList<PlanePoint>> holes,
        Func<PlanePoint, double?> ground)
    {
        double? lowest = null;
        double south = double.MaxValue, north = double.MinValue;
        IReadOnlyList<PlanePoint>[] rings = [ring, .. holes];

        void Take(double e, double n)
        {
            if (ground(new PlanePoint((float)e, (float)n)) is double height)
            {
                lowest = Math.Min(lowest ?? height, height);
            }
        }

        foreach (IReadOnlyList<PlanePoint> part in rings)
        {
            for (int i = 0, j = part.Count - 1; i < part.Count; j = i++)
            {
                PlanePoint a = part[j], b = part[i];
                south = Math.Min(south, b.NorthMetres);
                north = Math.Max(north, b.NorthMetres);
                double dx = (double)b.EastMetres - a.EastMetres, dy = (double)b.NorthMetres - a.NorthMetres;
                int steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((dx * dx) + (dy * dy))));
                for (int k = 1; k <= steps; k++)
                {
                    Take(a.EastMetres + (dx * k / steps), a.NorthMetres + (dy * k / steps));
                }
            }
        }

        // Inside, row by row between the edges: the cost follows the area, not the box around it.
        var crossings = new List<double>();
        for (double n = Math.Ceiling(south); n <= north; n++)
        {
            crossings.Clear();
            foreach (IReadOnlyList<PlanePoint> part in rings)
            {
                for (int i = 0, j = part.Count - 1; i < part.Count; j = i++)
                {
                    PlanePoint a = part[i], b = part[j];
                    if ((a.NorthMetres > n) != (b.NorthMetres > n))
                    {
                        crossings.Add((((double)b.EastMetres - a.EastMetres) * (n - a.NorthMetres)
                            / (b.NorthMetres - a.NorthMetres)) + a.EastMetres);
                    }
                }
            }

            crossings.Sort();
            for (int i = 1; i < crossings.Count; i += 2)
            {
                for (double e = Math.Ceiling(crossings[i - 1]); e <= crossings[i]; e++)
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

}
        }

        return inside;
    }
}
