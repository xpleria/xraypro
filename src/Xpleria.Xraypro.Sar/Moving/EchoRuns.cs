using Xpleria.Xraypro.Sar.Imaging;

namespace Xpleria.Xraypro.Sar.Moving;

/// <summary>
/// Collects where the echoes of one vehicle can land: rectangles of pixels, one for each step of the exposure. Each row
/// then gets one run of columns that holds all of them.
/// </summary>
/// <param name="rows">Rows of the image.</param>
/// <param name="columns">Its columns.</param>
internal sealed class EchoExtent(int rows, int columns)
{
    private readonly List<(int Top, int Bottom, int Left, int Right)> _parts = [];

    /// <summary>Adds a rectangle in pixel coordinates. What lies outside the image is left out.</summary>
    public void Add(double top, double bottom, double left, double right)
    {
        // False for NaN as well.
        if (bottom > 0 && top < rows && right > 0 && left < columns)
        {
            _parts.Add((
                (int)Math.Max(0, Math.Floor(top)), (int)Math.Min(rows, Math.Ceiling(bottom)),
                (int)Math.Max(0, Math.Floor(left)), (int)Math.Min(columns, Math.Ceiling(right))));
        }
    }

    /// <summary>Whether nothing lands in the image.</summary>
    public bool IsEmpty => _parts.Count == 0;

    /// <summary>The runs, from the first row that is touched.</summary>
    public (int FirstRow, (int First, int End)[] Runs) ToRuns()
    {
        int first = _parts.Min(part => part.Top);
        var runs = new (int First, int End)[_parts.Max(part => part.Bottom) - first];
        foreach ((int top, int bottom, int left, int right) in _parts)
        {
            for (int row = top; row < bottom; row++)
            {
                ref (int First, int End) run = ref runs[row - first];
                run = run.End == 0 ? (left, right) : (Math.Min(run.First, left), Math.Max(run.End, right));
            }
        }

        return (first, runs);
    }
}

/// <summary>
/// The echoes of one vehicle as integers with the scale of <see cref="RowSums"/>, so their order does not matter. Only one
/// thread may write to it.
/// </summary>
internal sealed class EchoRuns
{
    private readonly int _firstRow;
    private readonly (int First, int End)[] _runs;
    private readonly int[] _starts;
    private readonly long[] _sums;

    /// <param name="firstRow">First row.</param>
    /// <param name="runs">Columns of each row.</param>
    public EchoRuns(int firstRow, (int First, int End)[] runs)
    {
        _firstRow = firstRow;
        _runs = runs;
        _starts = new int[runs.Length];
        int cells = 0;
        for (int i = 0; i < runs.Length; i++)
        {
            _starts[i] = cells;
            cells = checked(cells + (runs[i].End - runs[i].First));
        }

        _sums = new long[cells];
    }

    /// <summary>Pixels of some runs.</summary>
    public static long Cells((int First, int End)[] runs) => runs.Sum(run => (long)run.End - run.First);

    /// <summary>Memory for some runs.</summary>
    public static long BytesFor((int First, int End)[] runs) => (Cells(runs) * sizeof(long)) + (runs.Length * 3L * sizeof(int));

    /// <summary>
    /// Spreads energy evenly along a straight line between two places in pixel coordinates. What lies outside the runs is
    /// left out.
    /// </summary>
    public void Add((double Row, double Column) from, (double Row, double Column) to, double energy)
    {
        double down = to.Row - from.Row;
        double low = Math.Min(from.Row, to.Row);
        double high = Math.Max(from.Row, to.Row);
        int first = (int)Math.Max(_firstRow, Math.Floor(low));
        int last = (int)Math.Min(_firstRow + _runs.Length - 1.0, Math.Floor(high));
        for (int row = first; row <= last; row++)
        {
            if (high - low < 1e-9)
            {
                Across(row, from.Column, to.Column, energy);
                return;
            }

            double one = Math.Clamp((row - from.Row) / down, 0, 1);
            double other = Math.Clamp((row + 1 - from.Row) / down, 0, 1);
            Across(
                row, from.Column + (one * (to.Column - from.Column)), from.Column + (other * (to.Column - from.Column)),
                energy * Math.Abs(other - one));
        }
    }

    /// <summary>Forgets all echoes.</summary>
    public void Clear() => Array.Clear(_sums);

    /// <summary>Adds the echoes in some rows to those of the image.</summary>
    public void AddTo(RowSums sums, int firstRow, int rows)
    {
        int end = Math.Min(firstRow + rows, _firstRow + _runs.Length);
        for (int row = Math.Max(firstRow, _firstRow); row < end; row++)
        {
            (int first, int last) = _runs[row - _firstRow];
            sums.AddRaw(row, first, _sums.AsSpan(_starts[row - _firstRow], last - first));
        }
    }

    private void Across(int row, double from, double to, double energy)
    {
        (int first, int end) = _runs[row - _firstRow];
        Span<long> sums = _sums.AsSpan(_starts[row - _firstRow], end - first);
        (double low, double high) = from <= to ? (from, to) : (to, from);
        double width = high - low;
        int last = (int)Math.Min(end - 1.0, Math.Floor(high));
        for (int column = (int)Math.Max(first, Math.Floor(low)); column <= last; column++)
        {
            double share = width < 1e-9 ? 1 : (Math.Min(high, column + 1.0) - Math.Max(low, column)) / width;
            sums[column - first] += (long)Math.Round(energy * share * RowSums.Scale);
            if (width < 1e-9)
            {
                return;
            }
        }
    }
}
