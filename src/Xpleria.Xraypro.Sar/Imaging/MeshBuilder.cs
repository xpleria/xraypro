using System.Numerics;
using System.Runtime.InteropServices;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>Collects triangles and the flat surfaces they belong to.</summary>
internal sealed class MeshBuilder
{
    private readonly List<Vector3> _vertices = [];
    private readonly List<Face> _faces = [];
    private readonly List<int> _faceOfTriangle = [];

    /// <summary>The corners of all triangles so far, three for each.</summary>
    public ReadOnlySpan<Vector3> Vertices => CollectionsMarshal.AsSpan(_vertices);

    /// <summary>Starts a flat surface; the triangles that follow belong to it.</summary>
    public void Begin(SurfaceClass material, Vector3 normal) => _faces.Add(new Face(material, normal));

    /// <summary>Adds a triangle to the current surface.</summary>
    public void Triangle(Vector3 a, Vector3 b, Vector3 c)
    {
        _vertices.Add(a);
        _vertices.Add(b);
        _vertices.Add(c);
        _faceOfTriangle.Add(_faces.Count - 1);
    }

    /// <summary>
    /// Adds a flat polygon without inward corners as a surface of its own, counter-clockwise seen from outside.
    /// One without an area is left out.
    /// </summary>
    public void Polygon(SurfaceClass material, params ReadOnlySpan<Vector3> corners)
    {
        // Counted from the first corner, so that nothing is lost far from the origin.
        Vector3 twice = Vector3.Zero;
        for (int i = 1; i + 1 < corners.Length; i++)
        {
            twice += Vector3.Cross(corners[i] - corners[0], corners[i + 1] - corners[0]);
        }

        float length = twice.Length();
        if (!(length > 1e-6f))
        {
            return;
        }

        Begin(material, twice / length);
        for (int i = 1; i + 1 < corners.Length; i++)
        {
            Triangle(corners[0], corners[i], corners[i + 1]);
        }
    }

    /// <summary>Finishes the mesh.</summary>
    public SceneMesh ToMesh(HeightField terrain, ClassGrid? classes, long objectBytes) =>
        new(ToGeometry(terrain), [.. _faces], [.. _faceOfTriangle], classes, objectBytes);

    /// <summary>The flat surface of a triangle.</summary>
    public Face FaceOf(int triangle) => _faces[_faceOfTriangle[triangle]];

    /// <summary>What the rays hit.</summary>
    public RayGeometry ToGeometry(HeightField? terrain = null)
    {
        var indices = new uint[_vertices.Count];
        for (int i = 0; i < indices.Length; i++)
        {
            indices[i] = (uint)i;
        }

        return new RayGeometry(_vertices.ToArray(), indices, terrain);
    }
}
