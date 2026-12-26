using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>Finds outlines whose sides cross. It needs nothing but the points, so map code could use it as well.</summary>
internal static class OutlineCheck
{
    /// <summary>
    /// Whether two sides cross in a point inside both. Sides that only touch do not count: map data contain them,
    /// and they can be triangulated.
    /// </summary>
    /// <param name="rings">The outline and its holes, each closed without repeating its first point.</param>
    /// <param name="ct">Cancels the work, which grows with the square of the points if the sides lie side by side.</param>
    public static bool HasCrossing(IReadOnlyList<IReadOnlyList<PlanePoint>> rings, CancellationToken ct)
    {
        var sides = new List<Side>(rings.Sum(ring => ring.Count));
        foreach (IReadOnlyList<PlanePoint> ring in rings)
        {
            for (int i = 0; i < ring.Count; i++)
            {
                sides.Add(new Side(ring[i], ring[i + 1 < ring.Count ? i + 1 : 0]));
            }
        }

        // Sorted from west to east, a side is compared only with those that begin before it ends.
        sides.Sort((a, b) => a.West.CompareTo(b.West));
        for (int i = 0; i < sides.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            for (int j = i + 1; j < sides.Count && sides[j].West <= sides[i].East; j++)
            {
                if (sides[i].South <= sides[j].North && sides[j].South <= sides[i].North && Cross(sides[i], sides[j]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether each hole lies inside the outline and in no other hole. It may touch them. Only for rings that do not
    /// cross: then the corners, the middles of the sides and one place inside speak for all of a hole. The corners are
    /// needed because a hole can lie across a side with two corners exactly on it, which does not count as a crossing.
    /// </summary>
    /// <param name="outline">The outline.</param>
    /// <param name="holes">Its holes.</param>
    /// <param name="ct">Cancels the work, which grows with the points of a hole times those of the other rings.</param>
    public static bool HolesLieInside(
        IReadOnlyList<PlanePoint> outline, IReadOnlyList<IReadOnlyList<PlanePoint>> holes, CancellationToken ct)
    {
        for (int i = 0; i < holes.Count; i++)
        {
            if (PlaceInside(holes[i]) is not (double east, double north))
            {
                // Without an area it does no harm.
                continue;
            }

            if (!Holds(outline, east, north) || !Edge(holes[i], ct).All(place => Holds(outline, place) || Touches(outline, place)))
            {
                return false;
            }

            for (int k = 0; k < holes.Count; k++)
            {
                ct.ThrowIfCancellationRequested();
                IReadOnlyList<PlanePoint> other = holes[k];
                if (k != i && (Holds(other, east, north)
                    || Edge(holes[i], ct).Any(place => Holds(other, place) && !Touches(other, place))))
                {
                    return false;
                }
            }
        }

        return true;
    }

    // The corners of a ring and the middles of its sides.
    private static IEnumerable<(double East, double North)> Edge(IReadOnlyList<PlanePoint> ring, CancellationToken ct)
    {
        for (int i = 0; i < ring.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            (PlanePoint a, PlanePoint b) = (ring[i], ring[i + 1 < ring.Count ? i + 1 : 0]);
            yield return (a.EastMetres, a.NorthMetres);
            yield return (((double)a.EastMetres + b.EastMetres) / 2, ((double)a.NorthMetres + b.NorthMetres) / 2);
        }
    }

    // Whether a place lies on a ring, within a millimetre and what a float leaves out far from the origin.
    private static bool Touches(IReadOnlyList<PlanePoint> ring, (double East, double North) place)
    {
        double near = 0.001 + (2.5e-7 * Math.Max(Math.Abs(place.East), Math.Abs(place.North)));
        for (int i = 0; i < ring.Count; i++)
        {
            (PlanePoint a, PlanePoint b) = (ring[i], ring[i + 1 < ring.Count ? i + 1 : 0]);
            (double alongEast, double alongNorth) = ((double)b.EastMetres - a.EastMetres, (double)b.NorthMetres - a.NorthMetres);
            (double east, double north) = (place.East - a.EastMetres, place.North - a.NorthMetres);
            double square = (alongEast * alongEast) + (alongNorth * alongNorth);
            double share = square > 0 ? Math.Clamp(((east * alongEast) + (north * alongNorth)) / square, 0, 1) : 0;
            (east, north) = (east - (share * alongEast), north - (share * alongNorth));
            if ((east * east) + (north * north) <= near * near)
            {
                return true;
            }
        }

        return false;
    }

    private static bool Holds(IReadOnlyList<PlanePoint> ring, (double East, double North) place) =>
        Holds(ring, place.East, place.North);

    // The middle of the widest part of a ring, halfway between the two neighbouring heights that lie farthest apart.
    private static (double East, double North)? PlaceInside(IReadOnlyList<PlanePoint> ring)
    {
        double[] norths = [.. ring.Select(point => (double)point.NorthMetres).Order()];
        (double gap, double north) = (0, 0);
        for (int i = 1; i < norths.Length; i++)
        {
            if (norths[i] - norths[i - 1] > gap)
            {
                (gap, north) = (norths[i] - norths[i - 1], (norths[i] + norths[i - 1]) / 2);
            }
        }

        List<double> crossings = Crossings(ring, north);
        crossings.Sort();
        (double width, double east) = (0, 0);
        for (int i = 0; i + 1 < crossings.Count; i += 2)
        {
            if (crossings[i + 1] - crossings[i] > width)
            {
                (width, east) = (crossings[i + 1] - crossings[i], (crossings[i + 1] + crossings[i]) / 2);
            }
        }

        return width > 0 ? (east, north) : null;
    }

    private static bool Holds(IReadOnlyList<PlanePoint> ring, double east, double north) =>
        Crossings(ring, north).Count(crossing => crossing < east) % 2 == 1;

    // Where a line from west to east crosses the sides.
    private static List<double> Crossings(IReadOnlyList<PlanePoint> ring, double north)
    {
        var crossings = new List<double>();
        for (int i = 0; i < ring.Count; i++)
        {
            (PlanePoint a, PlanePoint b) = (ring[i], ring[i + 1 < ring.Count ? i + 1 : 0]);
            if (a.NorthMetres > north != b.NorthMetres > north)
            {
                double share = (north - a.NorthMetres) / ((double)b.NorthMetres - a.NorthMetres);
                crossings.Add(a.EastMetres + (share * ((double)b.EastMetres - a.EastMetres)));
            }
        }

        return crossings;
    }

    private static bool Cross(Side a, Side b) =>
        Turn(a.From, a.To, b.From) * Turn(a.From, a.To, b.To) < 0
        && Turn(b.From, b.To, a.From) * Turn(b.From, b.To, a.To) < 0;

    // 1 if c lies to the left of the line from a to b, -1 to the right, 0 on it.
    private static int Turn(PlanePoint a, PlanePoint b, PlanePoint c) => Math.Sign(
        (((double)b.EastMetres - a.EastMetres) * ((double)c.NorthMetres - a.NorthMetres))
        - (((double)b.NorthMetres - a.NorthMetres) * ((double)c.EastMetres - a.EastMetres)));

    private readonly record struct Side(PlanePoint From, PlanePoint To)
    {
        public float West => Math.Min(From.EastMetres, To.EastMetres);

        public float East => Math.Max(From.EastMetres, To.EastMetres);

        public float South => Math.Min(From.NorthMetres, To.NorthMetres);

        public float North => Math.Max(From.NorthMetres, To.NorthMetres);
    }
}
