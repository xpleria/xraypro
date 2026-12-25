namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>
/// A picture that does not lie in the radar's own grid. It takes the rows of that grid as they are finished and
/// interpolates between the four nearest pixels. Only the picture is kept, not the radar's grid.
/// </summary>
internal sealed class TurnedImage : IPixelRows
{
    // Below this change of the radar's row per pixel, whole picture rows lie between two of its rows.
    private const double Level = 1e-6;

    private readonly float[] _values;
    private readonly byte[] _states;

    // The row before the block, then the block.
    private float[] _blockValues = [];
    private byte[] _blockStates = [];

    private readonly int _radarRows;
    private readonly int _radarColumns;

    // Pixels are counted from the anchor, in the picture and in the radar's grid. So a place is calculated from the same
    // numbers in every picture of a series, and all choose the same neighbour where two are equally near.
    private readonly double _firstRow;
    private readonly double _firstColumn;
    private readonly double _firstRadarRow;
    private readonly double _firstRadarColumn;
    private readonly double _sine;
    private readonly double _cosine;

    private int _next;
    private int _lastRows;
    private long _written;

    /// <param name="picture">The pixels of the picture.</param>
    /// <param name="frame">The radar's grid around it, from <see cref="ImagePlacement.ToFrame"/>.</param>
    public TurnedImage(ImageGrid picture, ImageFrame frame)
    {
        (Rows, Columns) = (picture.Rows, picture.Columns);
        (_radarRows, _radarColumns) = (frame.Rows, frame.Columns);
        (_sine, _cosine) = Trigonometry.SinCos((picture.LookDirectionDegrees - picture.OrientationDegrees) * Math.PI / 180);
        (double right, double down) = picture.ToPlane(new PixelPosition(0, 0));
        (_firstRow, _firstColumn) = (Math.Round(down / picture.PixelSpacingMetres), Math.Round(right / picture.PixelSpacingMetres));
        _firstRadarRow = Math.Round(frame.StartAlongMetres / frame.SpacingMetres);
        _firstRadarColumn = Math.Round(frame.StartAcrossMetres / frame.SpacingMetres);
        _values = new float[checked(Rows * Columns)];
        _states = new byte[_values.Length];
    }

    /// <summary>The picture, row after row.</summary>
    public (float[] Values, byte[] States) Arrays => (_values, _states);

    public int Rows { get; }

    public int Columns { get; }

    /// <summary>Takes finished rows of the radar's grid. They must come in order and without gaps.</summary>
    public void Take(IPixelRows radar, int firstRow, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(firstRow, _next);
        ArgumentOutOfRangeException.ThrowIfNotEqual(radar.Columns, _radarColumns);
        KeepLastRow(rows);
        for (int i = 0; i < rows; i++)
        {
            int start = (i + 1) * _radarColumns;
            radar.Read(firstRow + i, _blockValues.AsSpan(start, _radarColumns), _blockStates.AsSpan(start, _radarColumns));
        }

        // Every pixel whose upper neighbour is one of the rows from the kept one to the last but one.
        (double low, double high) = (firstRow - 1, firstRow + rows - 1);
        for (int row = 0; row < Rows; row++)
        {
            double down = _firstRow + row + 0.5;
            (int from, int end) = Between(
                (down * _sine) + ((_firstColumn + 0.5) * _cosine) - (_firstRadarRow + 0.5), low, high);
            for (int column = from; column < end; column++)
            {
                double right = _firstColumn + column + 0.5;
                double along = (down * _sine) + (right * _cosine);
                double radarRow = along - (_firstRadarRow + 0.5);
                if (radarRow >= low && radarRow < high)
                {
                    int nearest = (int)(Math.Floor(along) - _firstRadarRow - low);
                    Put((row * Columns) + column, radarRow - low, nearest, (right * _sine) - (down * _cosine));
                }
            }
        }

        _next += rows;
    }

    /// <summary>Checks that every pixel has its value.</summary>
    /// <exception cref="InvalidOperationException">Rows are missing, or a pixel lies outside the radar's grid.</exception>
    public void Complete()
    {
        if (_next != _radarRows || _written != _values.Length)
        {
            throw new InvalidOperationException(string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{_next} of {_radarRows} rows were taken and {_written} of {_values.Length} pixels were made."));
        }
    }

    /// <inheritdoc/>
    public void Read(int row, Span<float> values, Span<byte> states)
    {
        _values.AsSpan(row * Columns, Columns).CopyTo(values);
        _states.AsSpan(row * Columns, Columns).CopyTo(states);
    }

    // The last row of the block before becomes the first of the buffer.
    private void KeepLastRow(int rows)
    {
        int size = checked((rows + 1) * _radarColumns);
        (float[] values, byte[] states) = (_blockValues, _blockStates);
        if (_next > 0)
        {
            int last = _lastRows * _radarColumns;
            if (values.Length < size)
            {
                (_blockValues, _blockStates) = (new float[size], new byte[size]);
            }

            values.AsSpan(last, _radarColumns).CopyTo(_blockValues);
            states.AsSpan(last, _radarColumns).CopyTo(_blockStates);
        }
        else
        {
            (_blockValues, _blockStates) = (new float[size], new byte[size]);
        }

        _lastRows = rows;
    }

    // The columns of a picture row that can lie between two rows of the radar's grid, with one more on each side.
    private (int From, int End) Between(double atStart, double low, double high)
    {
        if (Math.Abs(_cosine) < Level)
        {
            // Over the whole row the change is at most one row, because no side has more than a million pixels.
            return atStart >= low - 1 && atStart <= high + 1 ? (0, Columns) : (0, 0);
        }

        (double a, double b) = ((low - atStart) / _cosine, (high - atStart) / _cosine);
        return (
            (int)Math.Clamp(Math.Floor(Math.Min(a, b)) - 1, 0, Columns),
            (int)Math.Clamp(Math.Ceiling(Math.Max(a, b)) + 2, 0, Columns));
    }

    // Shadow takes part with its value 0, so dark places stay dark. The state is that of the nearest pixel, which is
    // the one that holds the place.
    private void Put(int index, double row, int nearestRow, double across)
    {
        double column = across - (_firstRadarColumn + 0.5);
        int upper = (int)row;
        int left = (int)Math.Floor(column);
        int nearestColumn = (int)(Math.Floor(across) - _firstRadarColumn);
        (double down, double right) = (row - upper, column - left);
        int start = (upper * _radarColumns) + left;
        double above = (_blockValues[start] * (1 - right)) + (_blockValues[start + 1] * right);
        double below = (_blockValues[start + _radarColumns] * (1 - right)) + (_blockValues[start + _radarColumns + 1] * right);
        _values[index] = (float)((above * (1 - down)) + (below * down));
        _states[index] = _blockStates[
            start + (nearestRow > upper ? _radarColumns : 0) + (nearestColumn > left ? 1 : 0)];
        _written++;
    }
}
