using System.Globalization;
using System.Numerics;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Demo;

/// <summary>
/// Draws a north arrow, the direction in which the radar looks and a scale bar into the lower left corner, while the rows
/// pass on to a picture file. The marks replace the image below them, so a sink that keeps the values must not come after
/// this one.
/// </summary>
internal sealed class MarksSink(ISarImageSink next) : ISarImageSink
{
    // Sizes in units; a unit is a dot of the letters.
    private const int Arrow = 34;
    private const int Gap = 5;
    private const int Letter = 6;
    private const int LetterRows = 7;
    private const int High = Arrow + LetterRows + (3 * Gap);

    // Pixels of the shorter side of the image for each pixel of a unit.
    private const int PixelsPerUnit = 650;

    // Rows of five dots from the top; the leftmost dot is the highest bit.
    private static readonly Dictionary<char, byte[]> Letters = new()
    {
        ['0'] = [14, 17, 19, 21, 25, 17, 14],
        ['1'] = [4, 12, 4, 4, 4, 4, 14],
        ['2'] = [14, 17, 1, 2, 4, 8, 31],
        ['5'] = [31, 16, 30, 1, 1, 17, 14],
        ['A'] = [14, 17, 17, 31, 17, 17, 17],
        ['D'] = [30, 17, 17, 17, 17, 17, 30],
        ['N'] = [17, 25, 21, 19, 17, 17, 17],
        ['R'] = [30, 17, 17, 30, 20, 18, 17],
        ['k'] = [16, 16, 18, 20, 24, 20, 18],
        ['m'] = [0, 0, 26, 21, 21, 21, 21],
        [' '] = [0, 0, 0, 0, 0, 0, 0],
    };

    // True is white, false black.
    private bool[,] _box = new bool[0, 0];
    private int _columns;
    private int _left;
    private int _top;

    /// <summary>Whether the image was large enough for the marks.</summary>
    public bool Drawn => _box.Length > 0;

    public ValueTask BeginAsync(SarImageHeader header, CancellationToken ct)
    {
        _columns = header.Columns;
        ImageGrid grid = header.Grid;
        int unit = Math.Max(1, (int)Math.Round((double)Math.Min(grid.Columns, grid.Rows) / PixelsPerUnit));
        double metres = ScaleBar(grid.Columns * grid.PixelSpacingMetres / 6);
        int bar = Math.Max(1, (int)Math.Round(metres / grid.PixelSpacingMetres));
        string text = metres < 1000
            ? metres.ToString("0", CultureInfo.InvariantCulture) + " m"
            : (metres / 1000).ToString("0", CultureInfo.InvariantCulture) + " km";
        int last = Math.Max(bar, text.Length * Letter * unit);
        int width = (((2 * Arrow) + (4 * Gap)) * unit) + last;
        int height = High * unit;
        _left = Gap * unit;
        _top = grid.Rows - height - (Gap * unit);
        if (metres >= 1 && _left + width <= grid.Columns && _top >= 0)
        {
            _box = new bool[height, width];
            GeoPoint centre = header.Placement.Centre;
            DrawArrow(0, unit, Towards(grid, centre, 0), "N");
            DrawArrow(1, unit, Towards(grid, centre, header.Placement.LookDirectionDegrees), "RADAR");
            int start = ((2 * Arrow) + (3 * Gap)) * unit;
            int row = (Gap + Arrow - 4) * unit;
            Fill(row, start, 2 * unit, bar);
            Fill(row - (3 * unit), start, 5 * unit, unit);
            Fill(row - (3 * unit), start + bar - unit, 5 * unit, unit);
            Write(text, start + ((bar - (((text.Length * Letter) - 1) * unit)) / 2), unit);
        }

        return next.BeginAsync(header, ct);
    }

    public ValueTask WriteRowsAsync(
        int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct)
    {
        int first = Math.Max(firstRow, _top);
        int end = Math.Min(firstRow + (intensity.Length / _columns), _top + _box.GetLength(0));
        if (!Drawn || first >= end)
        {
            return next.WriteRowsAsync(firstRow, intensity, mask, ct);
        }

        // The rows belong to the library, so the marks go into a copy.
        float[] values = intensity.ToArray();
        byte[] states = mask.ToArray();
        for (int row = first; row < end; row++)
        {
            for (int column = 0; column < _box.GetLength(1); column++)
            {
                int at = ((row - firstRow) * _columns) + _left + column;
                values[at] = _box[row - _top, column] ? float.MaxValue : 0;
                states[at] = (byte)SarPixelState.Lit;
            }
        }

        return next.WriteRowsAsync(firstRow, values, states, ct);
    }

    public ValueTask CompleteAsync(ProductInfo info, CancellationToken ct) => next.CompleteAsync(info, ct);

    public ValueTask AbortAsync(Exception reason) => next.AbortAsync(reason);

    // The greatest of 1, 2, 5, 10, 20, 50 and so on that is not above the limit; 0 below 1 m.
    private static double ScaleBar(double limit)
    {
        double best = 0;
        for (double power = 1; power <= limit; power *= 10)
        {
            best = new[] { 1, 2, 5 }.Select(digit => digit * power).Where(length => length <= limit).Max();
        }

        return best;
    }

    // A direction on the ground as a direction in the image, length 1.
    private static Vector2 Towards(ImageGrid grid, GeoPoint centre, double azimuth)
    {
        PixelPosition from = grid.ToPixel(centre);
        PixelPosition to = grid.ToPixel(Geodesy.From(centre, azimuth, 100 * grid.PixelSpacingMetres).Point);
        return Vector2.Normalize(new Vector2((float)(to.Column - from.Column), (float)(to.Row - from.Row)));
    }

    private void DrawArrow(int place, int unit, Vector2 direction, string text)
    {
        int left = (Gap + (place * (Arrow + Gap))) * unit;
        int top = Gap * unit;
        int side = Arrow * unit;
        var middle = new Vector2(side / 2f);
        for (int row = 0; row < side; row++)
        {
            for (int column = 0; column < side; column++)
            {
                // Along the arrow from its middle, and across it, in units.
                Vector2 offset = (new Vector2(column + 0.5f, row + 0.5f) - middle) / unit;
                float along = Vector2.Dot(offset, direction);
                float across = Math.Abs((offset.X * direction.Y) - (offset.Y * direction.X));
                bool shaft = along is >= -16 and <= 5 && across <= 1.5f;
                bool head = along is >= 4 and <= 16 && across <= (16 - along) / 2;
                _box[top + row, left + column] = shaft || head;
            }
        }

        Write(text, left + ((side - (((text.Length * Letter) - 1) * unit)) / 2), unit);
    }

    private void Write(string text, int left, int unit)
    {
        int top = ((2 * Gap) + Arrow) * unit;
        for (int i = 0; i < text.Length; i++)
        {
            byte[] letter = Letters[text[i]];
            for (int row = 0; row < LetterRows; row++)
            {
                for (int dot = 0; dot < 5; dot++)
                {
                    if ((letter[row] & (16 >> dot)) != 0)
                    {
                        Fill(top + (row * unit), left + (((i * Letter) + dot) * unit), unit, unit);
                    }
                }
            }
        }
    }

    private void Fill(int top, int left, int rows, int columns)
    {
        for (int row = top; row < top + rows; row++)
        {
            for (int column = left; column < left + columns; column++)
            {
                _box[row, column] = true;
            }
        }
    }
}
