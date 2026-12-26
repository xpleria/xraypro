using LibTessDotNet;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>Divides an outline with holes into triangles. The only place that knows the package used for it.</summary>
internal static class Triangulation
{
    // Far beyond any scene. The squares of greater coordinates would overflow a float in the package.
    private const float Farthest = 1e6f;

    /// <summary>Corners of the triangles, three each, counter-clockwise seen from above.</summary>
    /// <param name="outline">Counter-clockwise, the first point not repeated.</param>
    /// <param name="holes">Clockwise.</param>
    /// <param name="field">Field that a refusal names.</param>
    /// <param name="name">Object that a refusal names.</param>
    /// <param name="ct">Cancels the check of the outline.</param>
    /// <exception cref="InvalidRequestException">The outline crosses itself, or a hole does not lie inside it.</exception>
    public static PlanePoint[] Divide(
        IReadOnlyList<PlanePoint> outline, IReadOnlyList<IReadOnlyList<PlanePoint>> holes, string field, string name,
        CancellationToken ct)
    {
        IReadOnlyList<PlanePoint>[] rings = [outline, .. holes];
        foreach (IReadOnlyList<PlanePoint> ring in rings)
        {
            foreach (PlanePoint point in ring)
            {
                CheckNear(field, name, point.EastMetres, point.NorthMetres);
            }
        }

        if (OutlineCheck.HasCrossing(rings, ct) || !OutlineCheck.HolesLieInside(outline, holes, ct))
        {
            throw Refused(field, name);
        }

        // Counted from the first point, a float keeps its precision far from the origin.
        PlanePoint origin = outline[0];
        var tess = new Tess();
        foreach (IReadOnlyList<PlanePoint> ring in rings)
        {
            var contour = new ContourVertex[ring.Count];
            for (int i = 0; i < contour.Length; i++)
            {
                contour[i].Position = new Vec3(
                    ring[i].EastMetres - origin.EastMetres, ring[i].NorthMetres - origin.NorthMetres, 0);
                contour[i].Data = ring[i];
            }

            tess.AddContour(contour, ContourOrientation.Original);
        }

        // The callback runs where points coincide, and where rounding makes touching sides meet beside a point.
        tess.Tessellate(
            WindingRule.Positive, ElementType.Polygons, 3,
            (position, data, _) => new PlanePoint(origin.EastMetres + position.X, origin.NorthMetres + position.Y),
            new Vec3(0, 0, 1));

        var corners = new PlanePoint[tess.ElementCount * 3];
        double covered = 0;
        for (int i = 0; i < corners.Length; i += 3)
        {
            for (int k = 0; k < 3; k++)
            {
                corners[i + k] = (PlanePoint)tess.Vertices[tess.Elements[i + k]].Data;
            }

            covered += Area(corners.AsSpan(i, 3));
        }

        // Holes are clockwise, so their areas are negative. The sums differ if a part of the outline runs the wrong way
        // round or twice.
        double expected = rings.Sum(ring => Area([.. ring]));
        if (Math.Abs(covered - expected) > 0.01 + (1e-6 * Math.Abs(expected)))
        {
            throw Refused(field, name);
        }

        return corners;
    }

    /// <summary>Refuses coordinates and sizes beyond any scene; NaN as well.</summary>
    /// <exception cref="InvalidRequestException">One is too great.</exception>
    internal static void CheckNear(string field, string name, params ReadOnlySpan<double> metres)
    {
        foreach (double value in metres)
        {
            if (!(Math.Abs(value) <= Farthest))
            {
                throw new InvalidRequestException(field, $"coordinates and sizes within 1000 km are expected for {name}.");
            }
        }
    }

    /// <summary>Area of a ring, positive if it runs counter-clockwise.</summary>
    internal static double Area(ReadOnlySpan<PlanePoint> ring)
    {
        double twice = 0;
        PlanePoint origin = ring[0];
        for (int i = 1; i + 1 < ring.Length; i++)
        {
            twice += (((double)ring[i].EastMetres - origin.EastMetres) * ((double)ring[i + 1].NorthMetres - origin.NorthMetres))
                - (((double)ring[i + 1].EastMetres - origin.EastMetres) * ((double)ring[i].NorthMetres - origin.NorthMetres));
        }

        return twice / 2;
    }

    /// <summary>The refusal of an outline.</summary>
    internal static InvalidRequestException Refused(string field, string name) =>
        new(field, $"an outline that does not cross itself, with its holes inside, is expected for {name}.");
}
