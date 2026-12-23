using System.Numerics;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Tracing;

/// <summary>The size of a prepared scene is known in advance, so that a refusal can leave room for it.</summary>
public sealed class SceneSizeTests
{
    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(0, 7, 300)]
    [InlineData(1, 2, 2)]
    [InlineData(2, 0, 0)]
    [InlineData(1000, 33, 64)]
    [InlineData(1000, 0, 0)]
    public async Task NoSceneIsLargerThanCalculatedBefore(int triangles, int rows, int columns)
    {
        // Triangles far apart, so that the tree divides them down to the last one.
        Vector3[] vertices = [.. Enumerable.Range(0, 3 * triangles)
            .Select(i => new Vector3((100 * (i / 3)) + (i % 3), i % 3 == 1 ? 1 : 0, i % 3))];
        HeightField? terrain = rows == 0
            ? null
            : new HeightField(Vector2.Zero, 1, rows, columns, new float[(rows + 1) * (columns + 1)]);
        var geometry = new RayGeometry(vertices, Enumerable.Range(0, vertices.Length).Select(i => (uint)i).ToArray(), terrain);
        await using IRayScene scene = await new ProcessorRayTracer().PrepareAsync(geometry, TestContext.Current.CancellationToken);
        long greatest = ProcessorRayScene.GreatestBytes(geometry);
        Assert.InRange(scene.SizeBytes, triangles == 0 ? greatest : 1, greatest);
    }
}
