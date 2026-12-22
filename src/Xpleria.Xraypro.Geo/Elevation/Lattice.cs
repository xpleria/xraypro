namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>
/// Cell numbers of a source counted from the zero of its system, not from the loaded window, so that
/// every window computes the same bits for the same cell. Turn is the number of columns in 360 degrees
/// of longitude, or 0 where columns do not come round again.
/// </summary>
internal readonly record struct Lattice(
    double SpacingX, double SpacingY, double PhaseX, double PhaseY, long FirstColumn, long FirstRow, long Turn)
{
    internal static Lattice Of(ElevationGrid grid)
    {
        (double phaseX, long column) = Split(grid.WestX / grid.SpacingX);
        (double phaseY, long row) = Split(grid.SouthY / grid.SpacingY);
        double cells = 360 / grid.SpacingX;
        long turn = grid.Descriptor.Crs.UtmZone == 0 && Math.Abs(cells - Math.Round(cells)) < 0.01
            ? (long)Math.Round(cells)
            : 0;
        return new Lattice(grid.SpacingX, grid.SpacingY, phaseX, phaseY, column, row, turn);
    }

    internal double X(int column)
    {
        double x = (FirstColumn + column + PhaseX) * SpacingX;

        // The same cell has one longitude, whichever side of 180 degrees the window starts on.
        long turns = Turn == 0 ? 0 : (long)Math.Floor((x + 180) / 360);
        return turns == 0 ? x : (FirstColumn + column - (turns * Turn) + PhaseX) * SpacingX;
    }

    internal double Y(int row) => (FirstRow + row + PhaseY) * SpacingY;

    /// <summary>The window's cell south-west of the place and the way from it to the next, 0 to 1.</summary>
    internal (int Column, int Row, double AlongX, double AlongY) Locate(double x, double y)
    {
        if (Turn != 0)
        {
            x -= 360 * Math.Floor((x + 180) / 360);
        }

        double column = (x / SpacingX) - PhaseX, row = (y / SpacingY) - PhaseY;
        double c = Math.Floor(column), r = Math.Floor(row);
        long across = (long)c - FirstColumn;
        if (Turn != 0)
        {
            across -= Turn * (long)Math.Round((double)across / Turn);
        }

        return ((int)across, (int)((long)r - FirstRow), column - c, row - r);
    }

    // The part below one cell is rounded to a millionth of a cell, which removes the window's rounding.
    private static (double Phase, long Cell) Split(double cells)
    {
        double whole = Math.Floor(cells);
        double phase = Math.Round(cells - whole, 6);
        return phase >= 1 ? (0, (long)whole + 1) : (phase, (long)whole);
    }
}
