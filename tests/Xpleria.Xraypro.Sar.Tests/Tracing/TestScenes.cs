using System.Numerics;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Tracing;

internal static class TestScenes
{
    public const float Far = 100_000;

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public static Ray Towards(Vector3 origin, Vector3 target, float minimum = 0, float maximum = Far) =>
        new(origin, minimum, Vector3.Normalize(target - origin), maximum);

    public static RayGeometry Triangles(params Vector3[] corners) =>
        new(corners, Enumerable.Range(0, corners.Length).Select(i => (uint)i).ToArray());

    /// <summary>A square of two triangles at a height, its south-west corner at (0, 0).</summary>
    public static Vector3[] Square(float side, float height) =>
    [
        new(0, 0, height), new(side, 0, height), new(side, side, height),
        new(0, 0, height), new(side, side, height), new(0, side, height),
    ];

    public static HeightField Terrain(
        int rows, int columns, float spacing, Func<int, int, float> height, Vector2 origin = default)
    {
        var heights = new float[(rows + 1) * (columns + 1)];
        for (int row = 0; row <= rows; row++)
        {
            for (int column = 0; column <= columns; column++)
            {
                heights[row * (columns + 1) + column] = height(row, column);
            }
        }

        return new HeightField(origin, spacing, rows, columns, heights);
    }

    /// <summary>The terrain as triangles in the order and with the corners that the contract gives.</summary>
    public static Vector3[] TerrainCorners(HeightField field)
    {
        var corners = new List<Vector3>();
        ReadOnlySpan<float> heights = field.Heights.Span;
        for (int row = 0; row < field.Rows; row++)
        {
            for (int column = 0; column < field.Columns; column++)
            {
                Vector3 southWest = Corner(field, heights, row, column);
                Vector3 southEast = Corner(field, heights, row, column + 1);
                Vector3 northEast = Corner(field, heights, row + 1, column + 1);
                Vector3 northWest = Corner(field, heights, row + 1, column);
                corners.AddRange([southWest, southEast, northEast, southWest, northEast, northWest]);
            }
        }

        return [.. corners];
    }

    public static Vector3 Direction(Random random)
    {
        while (true)
        {
            var point = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * 2 - Vector3.One;
            if (point.Length() is > 0.1f and < 1)
            {
                return Vector3.Normalize(point);
            }
        }
    }

    public static Vector3 Point(Random random, float size) =>
        (new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * 2 - Vector3.One) * size;

    public static async Task<RayHit[]> TraceAsync(IRayTracer tracer, RayGeometry geometry, Ray[] rays, RayQuery query = RayQuery.Nearest)
    {
        await using IRayScene scene = await tracer.PrepareAsync(geometry, Token);
        var hits = new RayHit[rays.Length];
        await scene.TraceAsync(rays, hits, query, Token);
        return hits;
    }

    private static Vector3 Corner(HeightField field, ReadOnlySpan<float> heights, int row, int column) => new(
        field.Origin.X + column * field.Spacing,
        field.Origin.Y + row * field.Spacing,
        heights[row * (field.Columns + 1) + column]);
}
