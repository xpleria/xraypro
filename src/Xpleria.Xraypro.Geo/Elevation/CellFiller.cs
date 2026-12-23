using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>How a cell got its height.</summary>
internal enum CellState : byte
{
    None = 0,
    Source = 1,
    Gap = 2,
    WaterLevel = 3,
    River = 4,
    Margin = 5,
}

/// <summary>
/// Gives each cell of a source window its height (page 35, "Elevation coverage, gaps and water").
/// A value depends on the source's data and the water bodies only, never on the requested area, as
/// long as the window reaches <see cref="MarginReachMetres"/> beyond the cell. Safe to ask from
/// several threads.
/// </summary>
internal sealed class CellFiller
{
    internal const double MarginReachMetres = 1000;
    internal const double GapMetres = 5;
    private const double RiverReachMetres = 200;

    private static readonly (int Column, int Row)[] Directions =
        [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)];

    private readonly ElevationGrid _grid;
    private readonly Lattice _lattice;
    private readonly SourcePlane _plane;
    private readonly IReadOnlyList<(WaterShape Shape, double? Level)> _water;
    private readonly WaterIndex _near;
    // Each cell is filled when first asked. 0 is not yet filled, else the state plus 1; it is written
    // after the height. Two threads that fill one cell at once write the same.
    private readonly float[] _heights;
    private readonly byte[] _states;
    private readonly Lock _indexing = new();
    private Columns? _index;

    internal CellFiller(ElevationGrid grid, SourcePlane plane, IReadOnlyList<(WaterShape, double?)> water)
    {
        _grid = grid;
        _lattice = Lattice.Of(grid);
        _plane = plane;
        _water = water;
        _near = new WaterIndex(grid, _lattice, plane, water);
        _heights = new float[(long)grid.Columns * grid.Rows];
        _states = new byte[_heights.Length];
    }

    // For a measuring run: what making the column index cost, and the cells filled by state.
    internal double IndexSeconds { get; private set; }

    internal string Filled()
    {
        var counts = new long[(int)CellState.Margin + 2];
        foreach (byte state in _states)
        {
            counts[state]++;
        }

        return string.Join(", ", Enum.GetValues<CellState>().Select(s => FormattableString.Invariant($"{s} {counts[(int)s + 1]}")));
    }

    internal (float Height, CellState State) At(int column, int row)
    {
        long at = ((long)row * _grid.Columns) + column;
        byte state = Volatile.Read(ref _states[at]);
        if (state != 0)
        {
            return (_heights[at], (CellState)(state - 1));
        }

        (float Height, CellState State) cell = Fill(column, row);
        _heights[at] = cell.Height;
        Volatile.Write(ref _states[at], (byte)(cell.State + 1));
        return cell;
    }

    private (float Height, CellState State) Fill(int column, int row)
    {
        float raw = _grid.At(column, row);
        if (Water(column, row) is (WaterShape shape, var level))
        {
            // A lake and the sea have their level, whatever the source says there.
            if (shape.Body.Kind != WaterKind.River)
            {
                return level is double value ? ((float)value, CellState.WaterLevel) : (float.NaN, CellState.None);
            }

            return float.IsFinite(raw) ? (raw, CellState.Source) : River(column, row);
        }

        if (float.IsFinite(raw))
        {
            return (raw, CellState.Source);
        }

        float gap = Gap(column, row);
        return float.IsFinite(gap) ? (gap, CellState.Gap) : Nearest(column, row);
    }

    /// <summary>The first water that holds the centre of the cell.</summary>
    internal (WaterShape, double?)? Water(int column, int row)
    {
        if (_near.At(column, row) is not { } near)
        {
            return null;
        }

        double x = _lattice.X(column);
        double y = _lattice.Y(row);
        foreach ((WaterShape shape, double? level) in near)
        {
            if (shape.Contains(x, y))
            {
                return (shape, level);
            }
        }

        return null;
    }

    /// <summary>True if any water holds the place, in the X and Y of the source.</summary>
    internal bool OnWater(double x, double y)
    {
        (int column, int row, _, _) = _lattice.Locate(x, y);
        IReadOnlyList<(WaterShape Shape, double? Level)>? near =
            (uint)column < (uint)_grid.Columns && (uint)row < (uint)_grid.Rows ? _near.At(column, row) : _water;
        for (int i = 0; i < (near?.Count ?? 0); i++)
        {
            if (near![i].Shape.Contains(x, y))
            {
                return true;
            }
        }

        return false;
    }

    private (double X, double Y) CellMetres(int row)
    {
        (double x, double y) = _plane.MetresPerUnit(_lattice.Y(row));
        return (_grid.SpacingX * x, _grid.SpacingY * y);
    }

    private float Gap(int column, int row)
    {
        (double width, double height) = CellMetres(row);
        (int Cells, double Length, float Value) along = Run(column, row, 1, 0, width);
        (int Cells, double Length, float Value) across = Run(column, row, 0, 1, height);

        // The shorter run wins; of two equal ones, the row.
        return float.IsFinite(along.Value) && !(float.IsFinite(across.Value) && across.Length < along.Length)
            ? along.Value
            : across.Value;
    }

    // The run of missing cells through this cell in one direction, at most 5 m or one cell long, between two heights.
    private (int Cells, double Length, float Value) Run(int column, int row, int dx, int dy, double cell)
    {
        int limit = Math.Max(1, (int)Math.Floor((GapMetres / cell) + 1e-9));
        (int before, float first) = End(column, row, -dx, -dy, limit);
        (int after, float last) = End(column, row, dx, dy, limit);
        int missing = before + after - 1;
        if (!float.IsFinite(first) || !float.IsFinite(last) || missing > limit)
        {
            return (0, 0, float.NaN);
        }

        float value = (float)(first + (((double)last - first) * before / (before + after)));
        return (missing, missing * cell, value);
    }

    // Steps to the first end: a height of the source, or water with a level.
    private (int Steps, float Height) End(int column, int row, int dx, int dy, int limit)
    {
        for (int step = 1; step <= limit; step++)
        {
            int c = column + (step * dx), r = row + (step * dy);
            if ((uint)c >= (uint)_grid.Columns || (uint)r >= (uint)_grid.Rows)
            {
                break;
            }

            if (Water(c, r) is (WaterShape shape, double level) && shape.Body.Kind != WaterKind.River)
            {
                return (step, (float)level);
            }

            float raw = _grid.At(c, r);
            if (float.IsFinite(raw))
            {
                return (step, raw);
            }
        }

        return (0, float.NaN);
    }

    private (float, CellState) River(int column, int row)
    {
        (double width, double height) = CellMetres(row);
        double sum = 0, weights = 0;
        foreach ((int dx, int dy) in Directions)
        {
            double step = Math.Sqrt((dx * dx * width * width) + (dy * dy * height * height));
            for (int n = 1; n * step <= RiverReachMetres; n++)
            {
                float raw = _grid.At(column + (n * dx), row + (n * dy));
                if (float.IsFinite(raw))
                {
                    sum += raw / (n * step);
                    weights += 1 / (n * step);
                    break;
                }
            }
        }

        return weights > 0 ? ((float)(sum / weights), CellState.River) : (float.NaN, CellState.None);
    }

    // The nearest height of the source within 1 km; of two equally near, the lower row, then column.
    private (float, CellState) Nearest(int column, int row)
    {
        (int[] below, int[] above) = Index();
        (double width, double height) = CellMetres(row);
        double best = MarginReachMetres * MarginReachMetres;
        int bestRow = -1, bestColumn = -1;
        for (int offset = 0; (double)offset * offset * width * width <= best; offset++)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                int c = column + (side * offset);
                if ((uint)c >= (uint)_grid.Columns || (offset == 0 && side > 0))
                {
                    continue;
                }

                long at = ((long)row * _grid.Columns) + c;
                foreach (int r in (ReadOnlySpan<int>)[below[at], above[at]])
                {
                    if (r < 0)
                    {
                        continue;
                    }

                    double east = offset * width, north = (r - row) * height;
                    double distance = (east * east) + (north * north);
                    if (distance < best
                        || (distance == best && (bestRow < 0 || r < bestRow || (r == bestRow && c < bestColumn))))
                    {
                        (best, bestRow, bestColumn) = (distance, r, c);
                    }
                }
            }
        }

        return bestRow < 0 ? (float.NaN, CellState.None) : (_grid.At(bestColumn, bestRow), CellState.Margin);
    }

    // For each cell the nearest row with a height in its column, downwards and upwards.
    private Columns Index()
    {
        if (Volatile.Read(ref _index) is { } made)
        {
            return made;
        }

        lock (_indexing)
        {
            if (_index is { } other)
            {
                return other;
            }

            long from = System.Diagnostics.Stopwatch.GetTimestamp();
            int columns = _grid.Columns, rows = _grid.Rows;
            var below = new int[(long)columns * rows];
            var above = new int[(long)columns * rows];
            for (int c = 0; c < columns; c++)
            {
                int last = -1;
                for (int r = 0; r < rows; r++)
                {
                    last = float.IsFinite(_grid.At(c, r)) ? r : last;
                    below[((long)r * columns) + c] = last;
                }

                last = -1;
                for (int r = rows - 1; r >= 0; r--)
                {
                    last = float.IsFinite(_grid.At(c, r)) ? r : last;
                    above[((long)r * columns) + c] = last;
                }
            }

            var index = new Columns(below, above);
            IndexSeconds = System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalSeconds;
            Volatile.Write(ref _index, index);
            return index;
        }
    }

    private sealed record Columns(int[] Below, int[] Above);
}
