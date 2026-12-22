using System.Globalization;
using System.Numerics;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>A flat surface of an object. All its triangles lie in one plane.</summary>
/// <param name="Class">Material.</param>
/// <param name="Normal">Direction away from the object, length 1.</param>
internal readonly record struct Face(SurfaceClass Class, Vector3 Normal);

/// <summary>
/// A scene as surfaces for the ray tracer. Objects are numbered in the order of the scene's lists, so equal scenes
/// give equal numbers.
/// </summary>
internal sealed class SceneMesh
{
    private readonly Face[] _faces;
    private readonly int[] _faceOfTriangle;

    private SceneMesh(RayGeometry geometry, Face[] faces, int[] faceOfTriangle)
    {
        Geometry = geometry;
        _faces = faces;
        _faceOfTriangle = faceOfTriangle;
        LowestMetres = double.PositiveInfinity;
        HighestMetres = double.NegativeInfinity;
        foreach (Vector3 vertex in geometry.Vertices.Span)
        {
            Include(vertex.Z);
        }

        foreach (float height in geometry.Terrain!.Heights.Span)
        {
            Include(height);
        }

        if (LowestMetres > HighestMetres)
        {
            throw new InvalidRequestException(nameof(Scene.Terrain), "at least one height is expected.");
        }

        // Comparisons with NaN, a height without data, are false.
        void Include(float height)
        {
            if (height < LowestMetres)
            {
                LowestMetres = height;
            }

            if (height > HighestMetres)
            {
                HighestMetres = height;
            }
        }
    }

    /// <summary>Lowest height in the scene.</summary>
    public double LowestMetres { get; private set; }

    /// <summary>Greatest height in the scene.</summary>
    public double HighestMetres { get; private set; }

    /// <summary>What the rays hit.</summary>
    public RayGeometry Geometry { get; }

    /// <summary>The flat surfaces of the objects.</summary>
    public ReadOnlySpan<Face> Faces => _faces;

    /// <summary>Position in <see cref="Faces"/> of a primitive that was hit, or -1 for the terrain.</summary>
    public int FaceOf(uint primitive) => primitive < (uint)_faceOfTriangle.Length ? _faceOfTriangle[primitive] : -1;

    /// <summary>Material of a primitive. The terrain has one class until surface patches are converted.</summary>
    public SurfaceClass ClassOf(uint primitive)
    {
        int face = FaceOf(primitive);
        return face < 0 ? SurfaceClass.UnknownGround : _faces[face].Class;
    }

    /// <summary>Normal of a primitive, length 1.</summary>
    public Vector3 NormalOf(uint primitive)
    {
        int face = FaceOf(primitive);
        if (face >= 0)
        {
            return _faces[face].Normal;
        }

        HeightField terrain = Geometry.Terrain!;
        (uint cell, uint half) = Math.DivRem(primitive - (uint)_faceOfTriangle.Length, 2);
        (int row, int column) = Math.DivRem((int)cell, terrain.Columns);
        ReadOnlySpan<float> heights = terrain.Heights.Span;
        int southWest = (row * (terrain.Columns + 1)) + column;
        int northWest = southWest + terrain.Columns + 1;
        (float east, float north) = half == 0
            ? (heights[southWest + 1] - heights[southWest], heights[northWest + 1] - heights[southWest + 1])
            : (heights[northWest + 1] - heights[northWest], heights[northWest] - heights[southWest]);
        return Vector3.Normalize(new Vector3(-east, -north, terrain.Spacing));
    }

    /// <summary>Converts a scene.</summary>
    /// <exception cref="InvalidRequestException">An outline cannot be divided into triangles.</exception>
    public static SceneMesh Create(Scene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (scene.Bridges.Length > 0 || scene.Props.Length > 0)
        {
            throw new NotSupportedException("Bridges and props are not converted yet.");
        }

        var builder = new Builder();
        for (int i = 0; i < scene.Solids.Length; i++)
        {
            Solid solid = scene.Solids[i];
            string name = solid.Id?.Value ?? string.Create(CultureInfo.InvariantCulture, $"entry {i} of the list");
            Add(builder, solid, name);
        }

        TerrainLayout layout = scene.Terrain.Layout;
        var terrain = new HeightField(
            new Vector2((float)layout.WestMetres, (float)layout.SouthMetres), (float)layout.SpacingMetres,
            layout.Rows - 1, layout.Columns - 1, scene.Terrain.Heights);
        return builder.ToMesh(terrain);
    }

    private static void Add(Builder builder, Solid solid, string name)
    {
        if (solid.Roof.Value != RoofShape.Flat)
        {
            throw new NotSupportedException("Only flat roofs are converted yet.");
        }

        float top = solid.TopUpMetres.Value;
        float bottom = solid.UndersideUpMetres?.Value ?? solid.BaseUpMetres;
        PlanePoint[] plan = Triangulation.Divide(
            solid.Outline, [.. solid.Holes.Select(hole => (IReadOnlyList<PlanePoint>)hole)], nameof(Scene.Solids), name);

        builder.Begin(SurfaceClass.Roof, Vector3.UnitZ);
        for (int i = 0; i < plan.Length; i += 3)
        {
            builder.Triangle(At(plan[i], top), At(plan[i + 1], top), At(plan[i + 2], top));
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
        AddWalls(builder, solid.Outline, bottom, top);
        foreach (IReadOnlyList<PlanePoint> hole in solid.Holes)
        {
            AddWalls(builder, hole, bottom, top);
        }
    }

    private static void AddWalls(Builder builder, IReadOnlyList<PlanePoint> ring, float bottom, float top)
    {
        for (int i = 0; i < ring.Count; i++)
        {
            PlanePoint a = ring[i];
            PlanePoint b = ring[i + 1 < ring.Count ? i + 1 : 0];
            var outward = new Vector3(b.NorthMetres - a.NorthMetres, a.EastMetres - b.EastMetres, 0);
            float length = outward.Length();
            if (!(length > 0))
            {
                continue;
            }

            builder.Begin(SurfaceClass.Concrete, outward / length);
            builder.Triangle(At(a, bottom), At(b, bottom), At(b, top));
            builder.Triangle(At(a, bottom), At(b, top), At(a, top));
        }
    }

    private static Vector3 At(PlanePoint point, float up) => new(point.EastMetres, point.NorthMetres, up);

    private sealed class Builder
    {
        private readonly List<Vector3> _vertices = [];
        private readonly List<Face> _faces = [];
        private readonly List<int> _faceOfTriangle = [];

        public void Begin(SurfaceClass material, Vector3 normal) => _faces.Add(new Face(material, normal));

        public void Triangle(Vector3 a, Vector3 b, Vector3 c)
        {
            _vertices.Add(a);
            _vertices.Add(b);
            _vertices.Add(c);
            _faceOfTriangle.Add(_faces.Count - 1);
        }

        public SceneMesh ToMesh(HeightField terrain)
        {
            var indices = new uint[_vertices.Count];
            for (int i = 0; i < indices.Length; i++)
            {
                indices[i] = (uint)i;
            }

            return new SceneMesh(
                new RayGeometry(_vertices.ToArray(), indices, terrain), [.. _faces], [.. _faceOfTriangle]);
        }
    }
}
