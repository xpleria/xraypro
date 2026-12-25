using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Shared;

/// <summary>
/// The smallest rectangle around an outline. The same outline gives the same rectangle in every frame. One source file,
/// compiled into the scene source (height of a roof) and into SAR (its direction), so that both see the same one.
/// </summary>
/// <param name="AcrossEast">East part of the unit vector along the shorter side.</param>
/// <param name="AcrossNorth">North part of that vector.</param>
/// <param name="ShorterMetres">Length of the shorter side.</param>
/// <param name="LongerMetres">Length of the longer side.</param>
internal readonly record struct EnclosingRectangle(
    double AcrossEast, double AcrossNorth, double ShorterMetres, double LongerMetres)
{
    /// <summary>
    /// Areas and sides that differ by less than this part count as equal. Many outlines have two smallest rectangles of
    /// the same area, and rounding must not choose between them. Between the frames of two scenes the ratio of two areas
    /// moved by up to 2e-4 on 1,704 real outlines.
    /// </summary>
    public const double Margin = 3e-4;

    // Turned from the outline's first side, so that no usual angle (0, 45 or 90 degrees) lies where the count starts anew.
    private const double Before = 1;

    /// <summary>
    /// Finds it. Among rectangles of equal area the one with the shortest side counts; if those are equal too, or the
    /// rectangle is a square, the direction that comes first counter-clockwise from the outline's first side.
    /// </summary>
    /// <param name="outline">At least two different points, in the order of the map.</param>
    public static EnclosingRectangle Around(ImmutableArray<PlanePoint> outline)
    {
        // Counted from the first point, so that a place far from the frame's origin costs no digits.
        (double East, double North)[] points =
        [
            .. outline.Select(p => ((double)p.EastMetres - outline[0].EastMetres, (double)p.NorthMetres - outline[0].NorthMetres)),
        ];
        var found = new List<EnclosingRectangle>();
        List<(double East, double North)> hull = Hull(points);
        for (int i = 0; i < hull.Count; i++)
        {
            // The smallest rectangle around a set of points shares a side with their convex hull.
            ((double e, double n), (double nextE, double nextN)) = (hull[i], hull[(i + 1) % hull.Count]);
            double length = Math.Sqrt(((nextE - e) * (nextE - e)) + ((nextN - n) * (nextN - n)));
            if (length > 0)
            {
                (double east, double north) = ((nextE - e) / length, (nextN - n) / length);
                (double along, double across) = (Extent(points, east, north), Extent(points, -north, east));
                bool square = Math.Min(along, across) >= Math.Max(along, across) * (1 - Margin);
                if (along <= across || square)
                {
                    found.Add(new(east, north, Math.Min(along, across), Math.Max(along, across)));
                }

                if (across < along || square)
                {
                    found.Add(new(-north, east, Math.Min(along, across), Math.Max(along, across)));
                }
            }
        }

        if (found.Count == 0)
        {
            return new(1, 0, 0, 0);
        }

        double area = found.Min(r => r.ShorterMetres * r.LongerMetres) * (1 + Margin);
        found.RemoveAll(r => r.ShorterMetres * r.LongerMetres > area);
        double side = found.Min(r => r.ShorterMetres) * (1 + Margin);
        found.RemoveAll(r => r.ShorterMetres > side);
        (double East, double North) first = points.First(p => p != (0, 0));
        return found.MinBy(r => Turned(first, r));
    }

    private static double Turned((double East, double North) first, EnclosingRectangle r)
    {
        double degrees = Math.Atan2(
            (first.East * r.AcrossNorth) - (first.North * r.AcrossEast),
            (first.East * r.AcrossEast) + (first.North * r.AcrossNorth)) * 180 / Math.PI;
        return (degrees + Before + 360) % 180;
    }

    private static double Extent((double East, double North)[] points, double east, double north)
    {
        (double low, double high) = (double.PositiveInfinity, double.NegativeInfinity);
        foreach ((double e, double n) in points)
        {
            double at = (e * east) + (n * north);
            (low, high) = (Math.Min(low, at), Math.Max(high, at));
        }

        return high - low;
    }

    private static List<(double East, double North)> Hull((double East, double North)[] points)
    {
        (double East, double North)[] sorted = [.. points.Distinct().Order()];
        var hull = new List<(double East, double North)>();
        foreach ((double East, double North)[] pass in new[] { sorted, [.. sorted.AsEnumerable().Reverse()] })
        {
            int start = hull.Count;
            foreach ((double East, double North) p in pass)
            {
                while (hull.Count >= start + 2 && Turn(hull[^2], hull[^1], p) <= 0)
                {
                    hull.RemoveAt(hull.Count - 1);
                }

                hull.Add(p);
            }

            hull.RemoveAt(hull.Count - 1);
        }

        return hull;
    }

    private static double Turn((double East, double North) a, (double East, double North) b, (double East, double North) c) =>
        ((b.East - a.East) * (c.North - a.North)) - ((b.North - a.North) * (c.East - a.East));
}
