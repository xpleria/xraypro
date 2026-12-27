using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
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
    private readonly ClassGrid? _classes;

    /// <summary>Called by <see cref="MeshBuilder"/> only.</summary>
    internal SceneMesh(RayGeometry geometry, Face[] faces, int[] faceOfTriangle, ClassGrid? classes, long objectBytes)
    {
        SizeBytes = objectBytes + (classes?.SizeBytes ?? 0)
            + ((long)geometry.Vertices.Length * Unsafe.SizeOf<Vector3>()) + ((long)geometry.Indices.Length * sizeof(uint))
            + ((long)geometry.Terrain!.Heights.Length * sizeof(float))
            + ((long)faces.Length * Unsafe.SizeOf<Face>()) + ((long)faceOfTriangle.Length * sizeof(int));
        _classes = classes;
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

    /// <summary>Memory of the mesh, the terrain, the materials and the scene's objects.</summary>
    public long SizeBytes { get; }

    /// <summary>What the rays hit.</summary>
    public RayGeometry Geometry { get; }

    /// <summary>The flat surfaces of the objects.</summary>
    public ReadOnlySpan<Face> Faces => _faces;

    /// <summary>Position in <see cref="Faces"/> of a primitive that was hit, or -1 for the terrain.</summary>
    public int FaceOf(uint primitive) => primitive < (uint)_faceOfTriangle.Length ? _faceOfTriangle[primitive] : -1;

    /// <summary>Material at a hit.</summary>
    /// <param name="primitive">What was hit.</param>
    /// <param name="east">Place of the hit; it matters on the terrain only.</param>
    /// <param name="north">Place of the hit.</param>
    public SurfaceClass ClassOf(uint primitive, double east, double north)
    {
        int face = FaceOf(primitive);
        return face >= 0 ? _faces[face].Class : _classes?.At(east, north) ?? SurfaceClass.UnknownGround;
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
    /// <param name="scene">The scene.</param>
    /// <param name="classSpacing">Cell size for the material of the terrain; the image's pixel spacing.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <param name="vehicles">Vehicles that stand still, in addition to the scene's own objects.</param>
    /// <exception cref="InvalidRequestException">An outline cannot be used.</exception>
    public static SceneMesh Create(
        Scene scene, double classSpacing, CancellationToken ct, ImmutableArray<Prop> vehicles = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var builder = new MeshBuilder();
        for (int i = 0; i < scene.Solids.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            Solid solid = scene.Solids[i];
            BuildingShapes.Add(builder, solid, solid.Id?.Value ?? Entry(i), ct);
        }

        for (int i = 0; i < scene.Bridges.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            BridgeDeck bridge = scene.Bridges[i];
            BuildingShapes.Add(builder, bridge, bridge.Id?.Value ?? Entry(i));
        }

        for (int i = 0; i < scene.Props.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            PropShapes.Add(builder, scene.Frame, scene.Terrain, scene.Props[i], Entry(i));
        }

        vehicles = vehicles.IsDefault ? [] : vehicles;
        for (int i = 0; i < vehicles.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            PropShapes.Add(builder, scene.Frame, scene.Terrain, vehicles[i], "a waiting vehicle");
        }

        TerrainLayout layout = scene.Terrain.Layout;
        var terrain = new HeightField(
            new Vector2((float)layout.WestMetres, (float)layout.SouthMetres), (float)layout.SpacingMetres,
            layout.Rows - 1, layout.Columns - 1, scene.Terrain.Heights);
        return builder.ToMesh(terrain, ClassGrid.Create(scene, classSpacing, ct), ObjectBytes(scene, vehicles.Length));

        static string Entry(int i) => string.Create(CultureInfo.InvariantCulture, $"entry {i} of the list");
    }

    // The lists of the scene stay in memory beside the mesh. An object without its outline is counted as 300 bytes
    // (estimated).
    private static long ObjectBytes(Scene scene, int vehicles)
    {
        long points = 0;
        foreach (Solid solid in scene.Solids)
        {
            points += solid.Outline.Length + solid.Holes.Sum(hole => (long)hole.Length);
        }

        foreach (SurfacePatch patch in scene.Surfaces)
        {
            points += patch.Outline.Length + patch.Holes.Sum(hole => (long)hole.Length);
        }

        long objects = (long)scene.Solids.Length + scene.Surfaces.Length + scene.Bridges.Length + scene.Props.Length + vehicles;
        return (points * Unsafe.SizeOf<PlanePoint>()) + (300 * objects);
    }
}
