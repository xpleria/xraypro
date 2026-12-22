using System.Numerics;

namespace Xpleria.Xraypro.Sar.Tracing;

/// <summary>
/// The surfaces that rays can hit: triangles and, optionally, terrain. Hits are numbered 0 to n - 1 for the triangles in
/// the order given, then n + 2 x (row x columns + column), plus 0 or 1, for the terrain.
/// </summary>
public sealed class RayGeometry
{
    /// <summary>Creates a geometry. The memories are not copied and must not change afterwards.</summary>
    /// <param name="vertices">Corner points in metres in the scene's local frame.</param>
    /// <param name="indices">Three positions in <paramref name="vertices"/> per triangle.</param>
    /// <param name="terrain">The terrain, if there is one.</param>
    public RayGeometry(ReadOnlyMemory<Vector3> vertices, ReadOnlyMemory<uint> indices, HeightField? terrain = null)
    {
        if (indices.Length % 3 != 0)
        {
            throw new ArgumentException("There must be three indices per triangle.", nameof(indices));
        }

        foreach (Vector3 vertex in vertices.Span)
        {
            if (!float.IsFinite(vertex.X) || !float.IsFinite(vertex.Y) || !float.IsFinite(vertex.Z))
            {
                throw new ArgumentException("Vertices must be finite.", nameof(vertices));
            }
        }

        foreach (uint index in indices.Span)
        {
            if (index >= (uint)vertices.Length)
            {
                throw new ArgumentException("An index points beyond the vertices.", nameof(indices));
            }
        }

        long primitives = indices.Length / 3 + (terrain is null ? 0 : 2L * terrain.Rows * terrain.Columns);
        if (primitives >= RayHit.None)
        {
            throw new ArgumentException("The geometry has more triangles than can be numbered.", nameof(terrain));
        }

        Vertices = vertices;
        Indices = indices;
        Terrain = terrain;
    }

    /// <summary>Corner points in metres in the scene's local frame.</summary>
    public ReadOnlyMemory<Vector3> Vertices { get; }

    /// <summary>Three positions in <see cref="Vertices"/> per triangle.</summary>
    public ReadOnlyMemory<uint> Indices { get; }

    /// <summary>The terrain, or null.</summary>
    public HeightField? Terrain { get; }
}
