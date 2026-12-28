using System.Numerics;
using System.Runtime.InteropServices;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>
/// A geometry as the card gets it, as one row of bytes: the corners and indices of the triangles, then those of the
/// terrain. It is written piece by piece, so nothing of it is ever held as a whole.
/// </summary>
internal sealed class CardGeometry
{
    /// <summary>The least room that <see cref="Write"/> needs: the indices of one terrain cell.</summary>
    public const int LeastRoom = 6 * sizeof(uint);

    private const int CornerBytes = 3 * sizeof(float);

    private readonly HeightField? _terrain;

    // Stands where the terrain has no height. No ray can hit it, but the card sees it, so it should not lie far away.
    private readonly float _standIn;

    public CardGeometry(RayGeometry source)
    {
        Source = source;
        Triangles = (uint)(source.Indices.Length / 3);
        IndicesAt = (long)source.Vertices.Length * CornerBytes;
        CornersAt = CellsAt = Bytes = IndicesAt + ((long)source.Indices.Length * sizeof(uint));
        if (source.Terrain is { } terrain && FirstHeight(terrain) is { } height)
        {
            _terrain = terrain;
            _standIn = height;
            TerrainTriangles = (uint)(2L * terrain.Rows * terrain.Columns);
            CellsAt = CornersAt + ((long)terrain.Heights.Length * CornerBytes);
            Bytes = CellsAt + (3L * TerrainTriangles * sizeof(uint));
        }
    }

    public RayGeometry Source { get; }

    public uint Triangles { get; }

    public uint TerrainTriangles { get; }

    /// <summary>Whether there is nothing that a ray could hit.</summary>
    public bool IsEmpty => Triangles == 0 && TerrainTriangles == 0;

    public uint Vertices => (uint)Source.Vertices.Length;

    public uint TerrainCorners => (uint)(_terrain?.Heights.Length ?? 0);

    /// <summary>Where the indices of the triangles start; their corners start at 0.</summary>
    public long IndicesAt { get; }

    /// <summary>Where the corners of the terrain start.</summary>
    public long CornersAt { get; }

    /// <summary>Where the indices of the terrain start.</summary>
    public long CellsAt { get; }

    /// <summary>Length of the whole.</summary>
    public long Bytes { get; }

    /// <summary>
    /// Writes the bytes from a place on, as many as fit or are left, and returns their number. The place is 0 or where the
    /// call before ended. <paramref name="target"/> is written in order and never read: it may be memory of the card.
    /// </summary>
    public int Write(long at, Span<byte> target)
    {
        int written = 0;
        while (at < Bytes && target.Length - written >= LeastRoom)
        {
            int room = (target.Length - written) / LeastRoom * LeastRoom;
            (long start, long end) = at < IndicesAt ? (0, IndicesAt)
                : at < CornersAt ? (IndicesAt, CornersAt)
                : at < CellsAt ? (CornersAt, CellsAt)
                : (CellsAt, Bytes);
            Span<byte> part = target.Slice(written, (int)Math.Min(room, end - at));
            if (start == CellsAt)
            {
                WriteCells((int)((at - start) / LeastRoom), MemoryMarshal.Cast<byte, uint>(part));
            }
            else if (start == CornersAt)
            {
                WriteCorners((int)((at - start) / CornerBytes), MemoryMarshal.Cast<byte, Vector3>(part));
            }
            else
            {
                // Cut before the cast: the bytes of a large mesh are more than a span can count.
                ReadOnlySpan<byte> source = at < IndicesAt
                    ? MemoryMarshal.AsBytes(Source.Vertices.Span.Slice((int)(at / CornerBytes), part.Length / CornerBytes))
                    : MemoryMarshal.AsBytes(Source.Indices.Span.Slice((int)((at - start) / sizeof(uint)), part.Length / sizeof(uint)));
                source.CopyTo(part);
            }

            at += part.Length;
            written += part.Length;
        }

        return written;
    }

    private static float? FirstHeight(HeightField terrain)
    {
        foreach (float height in terrain.Heights.Span)
        {
            if (!float.IsNaN(height))
            {
                return height;
            }
        }

        return null;
    }

    private void WriteCorners(int first, Span<Vector3> target)
    {
        HeightField terrain = _terrain!;
        ReadOnlySpan<float> heights = terrain.Heights.Span;
        (int row, int column) = Math.DivRem(first, terrain.Columns + 1);
        for (int i = 0; i < target.Length; i++)
        {
            float height = heights[first + i];

            // The same arithmetic as in the processor version, so that both have the same corners.
            target[i] = new Vector3(
                terrain.Origin.X + (column * terrain.Spacing),
                terrain.Origin.Y + (row * terrain.Spacing),
                float.IsNaN(height) ? _standIn : height);
            if (++column > terrain.Columns)
            {
                (row, column) = (row + 1, 0);
            }
        }
    }

    private void WriteCells(int first, Span<uint> target)
    {
        HeightField terrain = _terrain!;
        ReadOnlySpan<float> heights = terrain.Heights.Span;
        (int row, int column) = Math.DivRem(first, terrain.Columns);
        for (int i = 0; i < target.Length; i += 6)
        {
            int southWest = (row * (terrain.Columns + 1)) + column;
            int southEast = southWest + 1;
            int northWest = southWest + terrain.Columns + 1;
            int northEast = northWest + 1;
            if (float.IsNaN(heights[southWest] + heights[southEast] + heights[northWest] + heights[northEast]))
            {
                // Three times the same corner: such a triangle is never hit, and those after it keep their numbers.
                int corner = !float.IsNaN(heights[southWest]) ? southWest
                    : !float.IsNaN(heights[southEast]) ? southEast
                    : !float.IsNaN(heights[northWest]) ? northWest
                    : !float.IsNaN(heights[northEast]) ? northEast
                    : southWest;
                southWest = southEast = northWest = northEast = corner;
            }

            target[i] = (uint)southWest;
            target[i + 1] = (uint)southEast;
            target[i + 2] = (uint)northEast;
            target[i + 3] = (uint)southWest;
            target[i + 4] = (uint)northEast;
            target[i + 5] = (uint)northWest;
            if (++column == terrain.Columns)
            {
                (row, column) = (row + 1, 0);
            }
        }
    }
}
