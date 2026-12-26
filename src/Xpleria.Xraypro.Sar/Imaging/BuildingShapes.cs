using System.Numerics;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>Turns buildings and bridge decks into flat surfaces.</summary>
internal static class BuildingShapes
{
    /// <summary>Adds a building or a part of one.</summary>
    /// <param name="builder">Receives the surfaces.</param>
    /// <param name="solid">The building.</param>
    /// <param name="name">Name for a refusal.</param>
    /// <param name="ct">Cancels the check of the outline.</param>
    /// <exception cref="InvalidRequestException">The outline cannot be divided into triangles.</exception>
    public static void Add(MeshBuilder builder, Solid solid, string name, CancellationToken ct)
    {
        float top = solid.TopUpMetres.Value;
        float bottom = solid.UndersideUpMetres?.Value ?? solid.BaseUpMetres;
        Triangulation.CheckNear(nameof(Scene.Solids), name, top, bottom);
        PlanePoint[] plan = Triangulation.Divide(
            solid.Outline, [.. solid.Holes.Select(hole => (IReadOnlyList<PlanePoint>)hole)], nameof(Scene.Solids), name, ct);
        RoofForm? roof = RoofForm.Of(solid, plan);
        PlanePoint origin = solid.Outline[0];

        if (roof is null)
        {
            builder.Begin(SurfaceClass.Roof, Vector3.UnitZ);
            for (int i = 0; i < plan.Length; i += 3)
            {
                builder.Triangle(At(plan[i], top), At(plan[i + 1], top), At(plan[i + 2], top));
            }
        }
        else
        {
            AddSlopes(builder, roof, plan, origin);
        }

        // Without an underside the walls reach the lowest ground, and nothing can look in from below.
        if (solid.UndersideUpMetres is not null)
        {
            builder.Begin(SurfaceClass.Concrete, -Vector3.UnitZ);
            for (int i = 0; i < plan.Length; i += 3)
            {
                builder.Triangle(At(plan[i], bottom), At(plan[i + 2], bottom), At(plan[i + 1], bottom));
            }
        }

        // Holes run the other way round, so the outside of the object is to the right of every side.
        AddWalls(builder, solid.Outline, bottom, top, roof, origin);
        foreach (IReadOnlyList<PlanePoint> hole in solid.Holes)
        {
            AddWalls(builder, hole, bottom, top, roof, origin);
        }
    }

    /// <summary>Adds a bridge deck: top, underside, both sides and both ends.</summary>
    /// <exception cref="InvalidRequestException">It lies beyond any scene.</exception>
    public static void Add(MeshBuilder builder, BridgeDeck bridge, string name)
    {
        float thickness = bridge.ThicknessMetres.Value;
        IReadOnlyList<DeckSection> sections = bridge.Sections.Value;
        foreach (DeckSection section in sections)
        {
            Triangulation.CheckNear(
                nameof(Scene.Bridges), name, section.Left.EastMetres, section.Left.NorthMetres,
                section.Right.EastMetres, section.Right.NorthMetres, section.UpMetres, thickness);
        }

        for (int i = 0; i + 1 < sections.Count; i++)
        {
            (Vector3 leftA, Vector3 rightA, Vector3 lowLeftA, Vector3 lowRightA) = Corners(sections[i]);
            (Vector3 leftB, Vector3 rightB, Vector3 lowLeftB, Vector3 lowRightB) = Corners(sections[i + 1]);
            builder.Polygon(bridge.Class, leftA, rightA, rightB);
            builder.Polygon(bridge.Class, leftA, rightB, leftB);
            builder.Polygon(SurfaceClass.Concrete, lowLeftA, lowRightB, lowRightA);
            builder.Polygon(SurfaceClass.Concrete, lowLeftA, lowLeftB, lowRightB);
            builder.Polygon(SurfaceClass.Concrete, lowRightA, lowRightB, rightB, rightA);
            builder.Polygon(SurfaceClass.Concrete, lowLeftB, lowLeftA, leftA, leftB);
        }

        (Vector3 left, Vector3 right, Vector3 lowLeft, Vector3 lowRight) = Corners(sections[0]);
        builder.Polygon(SurfaceClass.Concrete, lowLeft, lowRight, right, left);
        (left, right, lowLeft, lowRight) = Corners(sections[^1]);
        builder.Polygon(SurfaceClass.Concrete, lowRight, lowLeft, left, right);

        (Vector3 Left, Vector3 Right, Vector3 LowLeft, Vector3 LowRight) Corners(DeckSection section) => (
            At(section.Left, section.UpMetres), At(section.Right, section.UpMetres),
            At(section.Left, section.UpMetres - thickness), At(section.Right, section.UpMetres - thickness));
    }

    private static void AddSlopes(MeshBuilder builder, RoofForm roof, PlanePoint[] plan, PlanePoint origin)
    {
        PlanPoint[] corners = [.. plan.Select(point => RoofForm.Relative(point, origin))];
        for (int slope = 0; slope < roof.Count; slope++)
        {
            builder.Begin(SurfaceClass.Roof, roof.Normal(slope));
            for (int i = 0; i < corners.Length; i += 3)
            {
                List<PlanPoint> part = roof.Cut(corners.AsSpan(i, 3), slope);
                for (int k = 1; k + 1 < part.Count; k++)
                {
                    builder.Triangle(On(part[0]), On(part[k]), On(part[k + 1]));
                }
            }
        }

        Vector3 On(PlanPoint point) => Roof(roof, point, origin);
    }

    private static void AddWalls(
        MeshBuilder builder, IReadOnlyList<PlanePoint> ring, float bottom, float top, RoofForm? roof, PlanePoint origin)
    {
        var corners = new List<Vector3>();
        for (int i = 0; i < ring.Count; i++)
        {
            PlanePoint a = ring[i];
            PlanePoint b = ring[i + 1 < ring.Count ? i + 1 : 0];
            corners.Clear();
            corners.Add(At(a, bottom));
            corners.Add(At(b, bottom));
            if (roof is null)
            {
                corners.Add(At(b, top));
                corners.Add(At(a, top));
            }
            else
            {
                PlanPoint from = RoofForm.Relative(a, origin);
                PlanPoint to = RoofForm.Relative(b, origin);
                corners.Add(Roof(roof, to, origin));
                foreach (PlanPoint bend in roof.Bends(to, from))
                {
                    corners.Add(Roof(roof, bend, origin));
                }

                corners.Add(Roof(roof, from, origin));
            }

            builder.Polygon(SurfaceClass.Concrete, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(corners));
        }
    }

    private static Vector3 Roof(RoofForm roof, PlanPoint point, PlanePoint origin) => new(
        (float)(origin.EastMetres + point.East), (float)(origin.NorthMetres + point.North), (float)roof.Height(point));

    private static Vector3 At(PlanePoint point, float up) => new(point.EastMetres, point.NorthMetres, up);
}
