using System.Numerics;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>A place in the plan with double precision, counted from the first point of an outline.</summary>
internal readonly record struct PlanPoint(double East, double North);

/// <summary>
/// The slopes of a roof. Every supported form is the lowest of one to four planes that rise from the sides of a
/// rectangle around the outline, so one way of cutting serves them all, whatever the outline looks like.
/// </summary>
internal sealed class RoofForm
{
    private readonly Slope[] _slopes;

    private RoofForm(Slope[] slopes) => _slopes = slopes;

    /// <summary>Number of slopes.</summary>
    public int Count => _slopes.Length;

    /// <summary>The slopes of a building's roof, or null if it is flat. Its highest point is the building's top.</summary>
    /// <param name="solid">The building.</param>
    /// <param name="plan">Its outline divided into triangles.</param>
    public static RoofForm? Of(Solid solid, IReadOnlyList<PlanePoint> plan)
    {
        RoofForm? form = OverRectangle(solid);
        if (form is null)
        {
            return null;
        }

        // The middle of the rectangle may lie outside the outline, and with it the roof's highest point.
        PlanPoint[] corners = [.. plan.Select(point => Relative(point, solid.Outline[0]))];
        double highest = double.NegativeInfinity;
        for (int slope = 0; slope < form.Count; slope++)
        {
            for (int i = 0; i < corners.Length; i += 3)
            {
                foreach (PlanPoint point in form.Cut(corners.AsSpan(i, 3), slope))
                {
                    highest = Math.Max(highest, form.Height(point));
                }
            }
        }

        double eaves = solid.TopUpMetres.Value - (double)solid.RoofHeightMetres.Value;
        double factor = solid.RoofHeightMetres.Value / (highest - eaves);
        return new RoofForm([.. form._slopes.Select(slope => new Slope(
            slope.East * factor, slope.North * factor, eaves + ((slope.Up - eaves) * factor)))]);
    }

    private static RoofForm? OverRectangle(Solid solid)
    {
        double rise = solid.RoofHeightMetres.Value;
        RoofShape shape = solid.Roof.Value;
        if (shape == RoofShape.Flat || !(rise > 0))
        {
            return null;
        }

        PlanPoint[] outline = [.. solid.Outline.Select(point => Relative(point, solid.Outline[0]))];
        PlanPoint fall;
        if (solid.RoofDirectionDegrees is double degrees)
        {
            (double sine, double cosine) = Math.SinCos(degrees * Math.PI / 180);
            fall = new PlanPoint(sine, cosine);
        }
        else
        {
            fall = ShorterSide(outline);

            // By rule a single slope falls towards an azimuth from 90 to below 270 degrees.
            if (fall.North > 0 || (fall.North == 0 && fall.East < 0))
            {
                fall = new PlanPoint(-fall.East, -fall.North);
            }
        }

        var along = new PlanPoint(-fall.North, fall.East);
        (double middle, double half) = Extent(outline, fall);
        (double middleAlong, double halfAlong) = Extent(outline, along);
        if (!(half > 1e-3 && halfAlong > 1e-3))
        {
            return null;
        }

        double eaves = solid.TopUpMetres.Value - rise;
        Slope Falling(PlanPoint towards, double centre, double reach, double run) => new(
            -rise / run * towards.East, -rise / run * towards.North, eaves + (rise / run * (reach + centre)));

        Slope down = Falling(fall, middle, half, half);
        Slope up = Falling(new PlanPoint(-fall.East, -fall.North), -middle, half, half);
        if (shape == RoofShape.Skillion)
        {
            return new RoofForm([Falling(fall, middle, half, 2 * half)]);
        }

        if (shape == RoofShape.Gabled)
        {
            return new RoofForm([down, up]);
        }

        // The ends of a hipped roof are as steep as its sides, unless the building is too short for that.
        double end = shape == RoofShape.Hipped ? Math.Min(half, halfAlong) : halfAlong;
        return new RoofForm(
        [
            down, up,
            Falling(along, middleAlong, halfAlong, end),
            Falling(new PlanPoint(-along.East, -along.North), -middleAlong, halfAlong, end),
        ]);
    }

    /// <summary>A point counted from an origin.</summary>
    public static PlanPoint Relative(PlanePoint point, PlanePoint origin) =>
        new((double)point.EastMetres - origin.EastMetres, (double)point.NorthMetres - origin.NorthMetres);

    /// <summary>Height of the roof above a point.</summary>
    public double Height(PlanPoint point)
    {
        double lowest = double.PositiveInfinity;
        foreach (Slope slope in _slopes)
        {
            lowest = Math.Min(lowest, slope.At(point));
        }

        return lowest;
    }

    /// <summary>Normal of a slope, upwards.</summary>
    public Vector3 Normal(int slope) =>
        Vector3.Normalize(new Vector3((float)-_slopes[slope].East, (float)-_slopes[slope].North, 1));

    /// <summary>The part of a triangle that lies under a slope; empty if there is none.</summary>
    public List<PlanPoint> Cut(ReadOnlySpan<PlanPoint> triangle, int slope)
    {
        List<PlanPoint> part = [.. triangle];
        for (int other = 0; other < _slopes.Length && part.Count > 0; other++)
        {
            if (other == slope)
            {
                continue;
            }

            var kept = new List<PlanPoint>(part.Count + 1);
            for (int i = 0; i < part.Count; i++)
            {
                PlanPoint a = part[i];
                PlanPoint b = part[i + 1 < part.Count ? i + 1 : 0];
                double over = Over(a, slope, other);
                double overNext = Over(b, slope, other);
                if (over <= 0)
                {
                    kept.Add(a);
                }

                if ((over < 0 && overNext > 0) || (over > 0 && overNext < 0))
                {
                    kept.Add(Crossing(a, b, slope, other));
                }
            }

            part = kept;
        }

        return part;
    }

    /// <summary>Points between two others where the roof bends, in their order.</summary>
    public List<PlanPoint> Bends(PlanPoint a, PlanPoint b)
    {
        var bends = new List<PlanPoint>();
        for (int one = 0; one < _slopes.Length; one++)
        {
            for (int two = one + 1; two < _slopes.Length; two++)
            {
                if (Over(a, one, two) * Over(b, one, two) < 0)
                {
                    PlanPoint point = Crossing(a, b, one, two);
                    if (_slopes[one].At(point) <= Height(point) + 1e-9)
                    {
                        bends.Add(point);
                    }
                }
            }
        }

        bends.Sort((p, q) => Distance(p).CompareTo(Distance(q)));
        return bends;

        double Distance(PlanPoint p) =>
            ((p.East - a.East) * (b.East - a.East)) + ((p.North - a.North) * (b.North - a.North));
    }

    private double Over(PlanPoint point, int one, int two) => _slopes[one].At(point) - _slopes[two].At(point);

    // Always counted from the same end, so that two neighbours that share a side get the same point.
    private PlanPoint Crossing(PlanPoint a, PlanPoint b, int one, int two)
    {
        if (b.East < a.East || (b.East == a.East && b.North < a.North))
        {
            (a, b) = (b, a);
        }

        double overA = Over(a, one, two);
        double share = overA / (overA - Over(b, one, two));
        return new PlanPoint(a.East + (share * (b.East - a.East)), a.North + (share * (b.North - a.North)));
    }

    private static (double Middle, double Half) Extent(PlanPoint[] points, PlanPoint axis)
    {
        double low = double.PositiveInfinity;
        double high = double.NegativeInfinity;
        foreach (PlanPoint point in points)
        {
            double at = (point.East * axis.East) + (point.North * axis.North);
            low = Math.Min(low, at);
            high = Math.Max(high, at);
        }

        return ((low + high) / 2, (high - low) / 2);
    }

    // The smallest rectangle around a set of points shares a side with their convex hull.
    private static PlanPoint ShorterSide(PlanPoint[] points)
    {
        var best = new PlanPoint(1, 0);
        double least = double.PositiveInfinity;
        List<PlanPoint> hull = Hull(points);
        for (int i = 0; i < hull.Count; i++)
        {
            PlanPoint a = hull[i];
            PlanPoint b = hull[i + 1 < hull.Count ? i + 1 : 0];
            double length = Math.Sqrt(Math.Pow(b.East - a.East, 2) + Math.Pow(b.North - a.North, 2));
            if (!(length > 0))
            {
                continue;
            }

            var side = new PlanPoint((b.East - a.East) / length, (b.North - a.North) / length);
            var across = new PlanPoint(-side.North, side.East);
            double halfSide = Extent(points, side).Half;
            double halfAcross = Extent(points, across).Half;

            // The margin keeps rounding from deciding between the equal sides of one rectangle.
            if (halfSide * halfAcross < least * (1 - 1e-6))
            {
                least = halfSide * halfAcross;
                best = halfSide < halfAcross ? side : across;
            }
        }

        return best;
    }

    private static List<PlanPoint> Hull(PlanPoint[] points)
    {
        PlanPoint[] sorted = [.. points.OrderBy(point => point.East).ThenBy(point => point.North)];
        var hull = new List<PlanPoint>();
        foreach (PlanPoint[] pass in new[] { sorted, [.. sorted.Reverse()] })
        {
            int start = hull.Count;
            foreach (PlanPoint point in pass)
            {
                while (hull.Count >= start + 2 && Turn(hull[^2], hull[^1], point) <= 0)
                {
                    hull.RemoveAt(hull.Count - 1);
                }

                hull.Add(point);
            }

            hull.RemoveAt(hull.Count - 1);
        }

        return hull;
    }

    private static double Turn(PlanPoint a, PlanPoint b, PlanPoint c) =>
        ((b.East - a.East) * (c.North - a.North)) - ((b.North - a.North) * (c.East - a.East));

    /// <summary>A plane: height = East * e + North * n + Up.</summary>
    private readonly record struct Slope(double East, double North, double Up)
    {
        public double At(PlanPoint point) => (East * point.East) + (North * point.North) + Up;
    }
}
