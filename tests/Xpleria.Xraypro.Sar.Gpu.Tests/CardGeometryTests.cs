using System.Numerics;
using System.Runtime.InteropServices;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tests.Tracing;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>What is sent to the card, above all at holes in the terrain.</summary>
public sealed class CardGeometryTests
{
    [Fact]
    public void Terrain_becomes_the_triangles_of_the_contract()
    {
        HeightField field = TestScenes.Terrain(3, 5, 2, (row, column) => 500 + (row * column), new(100, 200));
        RayGeometry square = TestScenes.Triangles(TestScenes.Square(10, 7));
        var geometry = new CardGeometry(new RayGeometry(square.Vertices, square.Indices, field));
        (Vector3[] corners, uint[] cells) = Terrain(geometry);

        Assert.Equal((2u, 30u), (geometry.Triangles, geometry.TerrainTriangles));
        Assert.Equal(TestScenes.TerrainCorners(field), cells.Select(corner => corners[corner]));
        byte[] all = Whole(geometry);
        Assert.Equal(square.Vertices.ToArray(), MemoryMarshal.Cast<byte, Vector3>(all.AsSpan(0, (int)geometry.IndicesAt)).ToArray());
        Assert.Equal(
            square.Indices.ToArray(),
            MemoryMarshal.Cast<byte, uint>(all.AsSpan((int)geometry.IndicesAt, (int)(geometry.CornersAt - geometry.IndicesAt))).ToArray());
    }

    [Fact]
    public void Cell_without_data_collapses_to_a_corner_that_has_data()
    {
        // The only hole is the corner in the middle; the four cells around it are left out.
        HeightField field = TestScenes.Terrain(4, 4, 1, (row, column) => row == 2 && column == 2 ? float.NaN : 500 + row + column);
        (Vector3[] corners, uint[] cells) = Terrain(new CardGeometry(new RayGeometry(default, default, field)));

        for (int cell = 0; cell < 16; cell++)
        {
            uint[] used = [.. cells.AsSpan(6 * cell, 6).ToArray().Distinct()];
            bool isHole = (cell / 4 is 1 or 2) && (cell % 4 is 1 or 2);
            Assert.Equal(isHole ? 1 : 4, used.Length);
            Assert.All(used, corner => Assert.NotEqual(12u, corner));
        }

        Assert.All(corners, corner => Assert.InRange(corner.Z, 500, 508));
    }

    [Fact]
    public void Cell_without_any_data_stays_at_a_height_of_the_terrain()
    {
        HeightField field = TestScenes.Terrain(6, 6, 1, (row, column) => row < 5 ? float.NaN : 500 + column);
        (Vector3[] corners, uint[] cells) = Terrain(new CardGeometry(new RayGeometry(default, default, field)));

        Assert.All(corners, corner => Assert.InRange(corner.Z, 500, 506));
        for (int cell = 0; cell < 36; cell++)
        {
            Assert.Equal(cell / 6 == 5 ? 4 : 1, cells.AsSpan(6 * cell, 6).ToArray().Distinct().Count());
        }
    }

    [Fact]
    public void Nothing_to_hit_is_empty()
    {
        Assert.True(new CardGeometry(new RayGeometry(default, default)).IsEmpty);
        Assert.True(new CardGeometry(new RayGeometry(default, default, TestScenes.Terrain(3, 3, 1, (_, _) => float.NaN))).IsEmpty);
        Assert.False(new CardGeometry(new RayGeometry(default, default, TestScenes.Terrain(3, 3, 1, (_, _) => 0))).IsEmpty);
    }

    [Theory]
    [InlineData(CardGeometry.LeastRoom)]
    [InlineData(CardGeometry.LeastRoom + 7)]
    [InlineData(10 * CardGeometry.LeastRoom)]
    public void Pieces_of_any_size_make_the_same_whole(int size)
    {
        // Five corners and three indices: neither part fills whole pieces.
        HeightField field = TestScenes.Terrain(4, 6, 1, (row, column) => (row * column) % 7 == 6 ? float.NaN : row - column);
        Vector3[] corners = [new(1, 2, 3), new(4, 5, 6), new(7, 8, 9), new(1, 0, 0), new(0, 1, 0)];
        var geometry = new CardGeometry(new RayGeometry(corners, new uint[] { 4, 0, 2 }, field));

        var pieces = new List<byte>();
        while (pieces.Count < geometry.Bytes)
        {
            byte[] piece = new byte[size];
            int written = geometry.Write(pieces.Count, piece);
            Assert.InRange(written, 1, size);
            pieces.AddRange(piece.AsSpan(0, written));
        }

        Assert.Equal(Whole(geometry), pieces);
        Assert.Equal(0, geometry.Write(geometry.Bytes, new byte[size]));
    }

    private static byte[] Whole(CardGeometry geometry)
    {
        byte[] all = new byte[geometry.Bytes + CardGeometry.LeastRoom];
        Assert.Equal(geometry.Bytes, geometry.Write(0, all));
        return all[..^CardGeometry.LeastRoom];
    }

    private static (Vector3[] Corners, uint[] Cells) Terrain(CardGeometry geometry)
    {
        ReadOnlySpan<byte> all = Whole(geometry);
        return (
            MemoryMarshal.Cast<byte, Vector3>(all[(int)geometry.CornersAt..(int)geometry.CellsAt]).ToArray(),
            MemoryMarshal.Cast<byte, uint>(all[(int)geometry.CellsAt..]).ToArray());
    }
}
