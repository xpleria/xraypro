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
    public static bool HasCrossing(IReadOnlyList<IReadOnlyList<PlanePoint>> rings)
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
