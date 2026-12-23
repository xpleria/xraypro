using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Xpleria.Xraypro.Sar.Tracing;

/// <summary>
/// Terrain with a pyramid of least and greatest heights. A block of the lowest level covers 2 x 2 cells, a block of every
/// further level 2 x 2 blocks of the one below.
/// </summary>
internal sealed class HeightPyramid
{
    /// <summary>At most three blocks wait per level, plus the four that were just added.</summary>
    public const int GreatestStack = 3 * 31 + 4;

    private readonly HeightField _field;
    private readonly uint _firstPrimitive;
    private readonly Level[] _levels;

    public HeightPyramid(HeightField field, uint firstPrimitive, CancellationToken ct)
    {
        _field = field;
        _firstPrimitive = firstPrimitive;

        var levels = new List<Level> { LowestLevel(field, ct) };
        while (levels[^1].Rows > 1 || levels[^1].Columns > 1)
        {
            levels.Add(NextLevel(levels[^1], ct));
        }

        _levels = [.. levels];

        Level top = _levels[^1];
        float heights = top.Low[0] <= top.High[0] ? Math.Max(Math.Abs(top.Low[0]), Math.Abs(top.High[0])) : 0;
        float east = Math.Max(Math.Abs(East(0)), Math.Abs(East(field.Columns)));
        float north = Math.Max(Math.Abs(North(0)), Math.Abs(North(field.Rows)));
        Extent = Math.Max(heights, Math.Max(east, north));
    }

    /// <summary>Memory of the levels, without the heights of the terrain.</summary>
    public long SizeBytes => _levels.Sum(level => 2L * level.Low.Length * sizeof(float));

    /// <summary>The same for a terrain of which only the number of cells is known.</summary>
    public static long BytesFor(long rows, long columns)
    {
        long bytes = 0;
        do
        {
            (rows, columns) = ((rows + 1) / 2, (columns + 1) / 2);
            bytes += 2L * (rows + (rows & 1)) * (columns + (columns & 1)) * sizeof(float);
        }
        while (rows > 1 || columns > 1);
        return bytes;
    }

    /// <summary>The largest coordinate, without its sign.</summary>
    public float Extent { get; }

    public void Trace(ref TracedRay ray, bool any, Span<Waiting> stack)
    {
        ReadOnlySpan<float> heights = _field.Heights.Span;
        Level top = _levels[^1];
        if (!ray.Crosses(
            Vector128.Create(East(0), North(0), top.Low[0], 0),
            Vector128.Create(East(_field.Columns), North(_field.Rows), top.High[0], 0),
            out float near))
        {
            return;
        }

        // The child in this position is the first one that the ray can reach.
        int nearest = (ray.InverseDirection.GetElement(0) < 0 ? 1 : 0) | (ray.InverseDirection.GetElement(1) < 0 ? 2 : 0);
        int waiting = 0;
        stack[waiting++] = new Waiting(_levels.Length - 1, 0, 0, near);
        while (waiting > 0)
        {
            Waiting block = stack[--waiting];
            if (block.Near > ray.BestDistance)
            {
                continue;
            }

            if (block.Level > 0)
            {
                uint crossed = CrossedChildren(ray, block, out Vector128<float> starts);
                for (int i = 3; i >= 0; i--)
                {
                    int child = i ^ nearest;
                    if ((crossed >> child & 1) != 0)
                    {
                        stack[waiting++] = new Waiting(
                            block.Level - 1, 2 * block.Row + (child >> 1), 2 * block.Column + (child & 1), starts.GetElement(child));
                    }
                }
            }
            else
            {
                for (int i = 0; i < 4; i++)
                {
                    int child = i ^ nearest;
                    TestCell(ref ray, heights, 2 * block.Row + (child >> 1), 2 * block.Column + (child & 1));
                }

                if (any && ray.HasHit)
                {
                    return;
                }
            }
        }
    }

    private float East(int column) => _field.Origin.X + column * _field.Spacing;

    private float North(int row) => _field.Origin.Y + row * _field.Spacing;

    /// <summary>Tests the four children of a block at once; bit 0 is south-west, bit 1 south-east, bit 2 north-west.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint CrossedChildren(in TracedRay ray, Waiting block, out Vector128<float> starts)
    {
        // The arithmetic must stay the same as in TracedRay.Crosses; see there.
        int shift = block.Level;
        int column = 2 * block.Column;
        int row = 2 * block.Row;
        (Vector128<float> eastStarts, Vector128<float> eastEnds) = Interval(
            ray, 0, East(Math.Min(column << shift, _field.Columns)), East(Math.Min((column + 1) << shift, _field.Columns)),
            East(Math.Min((column + 2) << shift, _field.Columns)));
        (Vector128<float> northStarts, Vector128<float> northEnds) = Interval(
            ray, 1, North(Math.Min(row << shift, _field.Rows)), North(Math.Min((row + 1) << shift, _field.Rows)),
            North(Math.Min((row + 2) << shift, _field.Rows)));
        northStarts = Vector128.Shuffle(northStarts, Vector128.Create(0, 0, 1, 1));
        northEnds = Vector128.Shuffle(northEnds, Vector128.Create(0, 0, 1, 1));

        Level children = _levels[block.Level - 1];
        Vector128<float> low = Four(children.Low, row * children.Stride + column, children.Stride);
        Vector128<float> high = Four(children.High, row * children.Stride + column, children.Stride);
        float inverse = ray.InverseDirection.GetElement(2);
        Vector128<float> first = inverse < 0 ? high : low;
        Vector128<float> last = inverse < 0 ? low : high;
        Vector128<float> upStarts = (first - Vector128.Create(ray.NearOrigin.GetElement(2))) * inverse;
        Vector128<float> upEnds = (last - Vector128.Create(ray.FarOrigin.GetElement(2))) * inverse;

        starts = Vector128.MaxNative(
            Vector128.MaxNative(eastStarts, northStarts), Vector128.MaxNative(upStarts, Vector128.Create(ray.MinimumDistance)));
        Vector128<float> ends = Vector128.MinNative(
            Vector128.MinNative(eastEnds, northEnds), Vector128.MinNative(upEnds, Vector128.Create(ray.BestDistance)));
        return Vector128.LessThanOrEqual(starts, ends).ExtractMostSignificantBits();
    }

    /// <summary>Where the ray crosses two neighbouring strips on one axis: lower, upper, lower, upper.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (Vector128<float> Starts, Vector128<float> Ends) Interval(
        in TracedRay ray, int axis, float lower, float middle, float upper)
    {
        float inverse = ray.InverseDirection.GetElement(axis);
        Vector128<float> lows = Vector128.Create(lower, middle, lower, middle);
        Vector128<float> highs = Vector128.Create(middle, upper, middle, upper);
        Vector128<float> first = inverse < 0 ? highs : lows;
        Vector128<float> last = inverse < 0 ? lows : highs;
        return ((first - Vector128.Create(ray.NearOrigin.GetElement(axis))) * inverse,
            (last - Vector128.Create(ray.FarOrigin.GetElement(axis))) * inverse);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Four(float[] values, int index, int stride)
    {
        ref float start = ref values[index];
        _ = values[index + stride + 1];
        return Vector128.Create(Vector64.LoadUnsafe(ref start), Vector64.LoadUnsafe(ref Unsafe.Add(ref start, stride)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void TestCell(ref TracedRay ray, ReadOnlySpan<float> heights, int row, int column)
    {
        if (row >= _field.Rows || column >= _field.Columns)
        {
            return;
        }

        int corner = row * (_field.Columns + 1) + column;
        float southWest = heights[corner];
        float southEast = heights[corner + 1];
        float northWest = heights[corner + _field.Columns + 1];
        float northEast = heights[corner + _field.Columns + 2];
        if (float.IsNaN(southWest + southEast + northWest + northEast))
        {
            return;
        }

        float west = East(column);
        float east = East(column + 1);
        float south = North(row);
        float north = North(row + 1);
        float low = Math.Min(Math.Min(southWest, southEast), Math.Min(northWest, northEast));
        float high = Math.Max(Math.Max(southWest, southEast), Math.Max(northWest, northEast));
        if (!ray.Crosses(Vector128.Create(west, south, low, 0), Vector128.Create(east, north, high, 0), out _))
        {
            return;
        }

        uint primitive = _firstPrimitive + 2 * ((uint)row * (uint)_field.Columns + (uint)column);
        Vector128<float> first = Vector128.Create(west, south, southWest, 0);
        Vector128<float> opposite = Vector128.Create(east, north, northEast, 0);
        ray.Test(first, Vector128.Create(east, south, southEast, 0), opposite, primitive);
        ray.Test(first, opposite, Vector128.Create(west, north, northWest, 0), primitive + 1);
    }

    private static Level LowestLevel(HeightField field, CancellationToken ct)
    {
        var level = new Level((field.Rows + 1) / 2, (field.Columns + 1) / 2);
        ReadOnlySpan<float> heights = field.Heights.Span;
        for (int row = 0; row < field.Rows; row++)
        {
            ct.ThrowIfCancellationRequested();
            ReadOnlySpan<float> south = heights.Slice(row * (field.Columns + 1), field.Columns + 1);
            ReadOnlySpan<float> north = heights.Slice((row + 1) * (field.Columns + 1), field.Columns + 1);
            for (int column = 0; column < field.Columns; column++)
            {
                float a = south[column], b = south[column + 1], c = north[column], d = north[column + 1];
                if (!float.IsNaN(a + b + c + d))
                {
                    level.Add(row / 2, column / 2, Math.Min(Math.Min(a, b), Math.Min(c, d)), Math.Max(Math.Max(a, b), Math.Max(c, d)));
                }
            }
        }

        return level;
    }

    private static Level NextLevel(Level below, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var level = new Level((below.Rows + 1) / 2, (below.Columns + 1) / 2);
        for (int row = 0; row < below.Rows; row++)
        {
            for (int column = 0; column < below.Columns; column++)
            {
                int index = row * below.Stride + column;
                level.Add(row / 2, column / 2, below.Low[index], below.High[index]);
            }
        }

        return level;
    }

    /// <summary>A block that is still to be visited, and where the ray enters it.</summary>
    public readonly record struct Waiting(int Level, int Row, int Column, float Near);

    /// <summary>
    /// One level. Its arrays have an even number of rows and columns, so that four children can always be read together.
    /// A block without data has a least height above its greatest and is therefore never crossed.
    /// </summary>
    private sealed class Level
    {
        public Level(int rows, int columns)
        {
            Rows = rows;
            Columns = columns;
            Stride = columns + (columns & 1);
            Low = new float[(rows + (rows & 1)) * Stride];
            High = new float[Low.Length];
            Low.AsSpan().Fill(float.PositiveInfinity);
            High.AsSpan().Fill(float.NegativeInfinity);
        }

        public int Rows { get; }

        public int Columns { get; }

        public int Stride { get; }

        public float[] Low { get; }

        public float[] High { get; }

        public void Add(int row, int column, float low, float high)
        {
            int index = row * Stride + column;
            Low[index] = Math.Min(Low[index], low);
            High[index] = Math.Max(High[index], high);
        }
    }
}
