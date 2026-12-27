namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>Finished rows of an image.</summary>
internal interface IPixelRows
{
    /// <summary>Pixels per row.</summary>
    int Columns { get; }

    /// <summary>Copies a row out as values and as <see cref="SarPixelState"/>, lit or shadow.</summary>
    void Read(int row, Span<float> values, Span<byte> states);
}

/// <summary>
/// The energy of some image rows as integers, so that the sums do not depend on the order of the contributions.
/// Only one thread may write to it.
/// </summary>
internal sealed class RowSums : IPixelRows
{
    /// <summary>What a pixel value of 1 is stored as.</summary>
    public const double Scale = 4294967296.0;

    private readonly long[] _sums;
    private readonly bool[] _lit;

    /// <param name="firstRow">Row of the image that comes first.</param>
    /// <param name="rows">Number of rows.</param>
    /// <param name="columns">Pixels per row.</param>
    public RowSums(int firstRow, int rows, int columns)
    {
        FirstRow = firstRow;
        Rows = rows;
        Columns = columns;
        _sums = new long[checked(rows * columns)];
        _lit = new bool[_sums.Length];
    }

    public int FirstRow { get; private set; }

    public int Rows { get; }

    public int Columns { get; }

    /// <summary>Forgets everything and starts at another row.</summary>
    public void Restart(int firstRow)
    {
        FirstRow = firstRow;
        Array.Clear(_sums);
        Array.Clear(_lit);
    }

    /// <summary>Whether a row is among these.</summary>
    public bool Holds(int row) => (uint)(row - FirstRow) < (uint)Rows;

    /// <summary>Value of a pixel; 1 is a surface as bright as its own area.</summary>
    public double Value(int row, int column) => _sums[Index(row, column)] / Scale;

    /// <summary>The stored integer.</summary>
    public long Raw(int row, int column) => _sums[Index(row, column)];

    /// <summary>Whether a lit interval touches the pixel. Without one it is shadow.</summary>
    public bool IsLit(int row, int column) => _lit[Index(row, column)];

    /// <inheritdoc/>
    public void Read(int row, Span<float> values, Span<byte> states)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)(row - FirstRow), (uint)Rows, nameof(row));
        int start = Index(row, 0);
        for (int column = 0; column < Columns; column++)
        {
            values[column] = (float)(_sums[start + column] / Scale);
            states[column] = (byte)(_lit[start + column] ? SarPixelState.Lit : SarPixelState.Shadow);
        }
    }

    /// <summary>
    /// Spreads energy evenly between two column coordinates, given in any order. What lies beside the image is left
    /// out. Without a width it all goes into one pixel.
    /// </summary>
    public void Add(int row, double from, double to, double energy)
    {
        // A wrong row would silently land in another one.
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)(row - FirstRow), (uint)Rows, nameof(row));
        (double low, double high) = from <= to ? (from, to) : (to, from);
        if (!(high > 0 && low < Columns))
        {
            // A width of 0 on the near edge still belongs to column 0.
            if (!(low == 0 && high == 0))
            {
                return;
            }
        }

        double width = high - low;
        if (width < 1e-9)
        {
            Put(row, Math.Max(0, (int)Math.Floor(low)), energy);
            return;
        }

        int first = (int)Math.Max(0, Math.Floor(low));
        int last = (int)Math.Min(Columns, Math.Ceiling(high)) - 1;
        for (int column = first; column <= last; column++)
        {
            double overlap = Math.Min(high, column + 1.0) - Math.Max(low, column);
            Put(row, column, energy * overlap / width);
        }
    }

    /// <summary>Adds stored integers to neighbouring pixels. One of 0 adds nothing, so its pixel stays as it is.</summary>
    public void AddRaw(int row, int firstColumn, ReadOnlySpan<long> values)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)(row - FirstRow), (uint)Rows, nameof(row));
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] != 0)
            {
                int index = Index(row, firstColumn + i);
                _sums[index] = checked(_sums[index] + values[i]);
                _lit[index] = true;
            }
        }
    }

    private void Put(int row, int column, double energy)
    {
        int index = Index(row, column);
        _sums[index] = checked(_sums[index] + (long)Math.Round(energy * Scale));
        _lit[index] = true;
    }

    private int Index(int row, int column) => ((row - FirstRow) * Columns) + column;
}
