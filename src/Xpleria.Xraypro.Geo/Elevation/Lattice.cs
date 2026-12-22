namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>
/// Cell numbers of a source counted from the zero of its system, not from the loaded window, so that
/// every window computes the same bits for the same cell.
/// </summary>
internal readonly record struct Lattice(double SpacingX, double SpacingY, double PhaseX, double PhaseY, long FirstColumn, long FirstRow)
{
    internal static Lattice Of(ElevationGrid grid)
    {
        (double phaseX, long column) = Split(grid.WestX / grid.SpacingX);
        (double phaseY, long row) = Split(grid.SouthY / grid.SpacingY);
        return new Lattice(grid.SpacingX, grid.SpacingY, phaseX, phaseY, column, row);
    }

    internal double X(int column) => (FirstColumn + column + PhaseX) * SpacingX;

    internal double Y(int row) => (FirstRow + row + PhaseY) * SpacingY;

    /// <summary>The window's cell south-west of the place and the way from it to the next, 0 to 1.</summary>
    internal (int Column, int Row, double AlongX, double AlongY) Locate(double x, double y)
    {
        double column = (x / SpacingX) - PhaseX, row = (y / SpacingY) - PhaseY;
        double c = Math.Floor(column), r = Math.Floor(row);
        return ((int)((long)c - FirstColumn), (int)((long)r - FirstRow), column - c, row - r);
    }

    // The part below one cell is rounded to a millionth of a cell, which removes the window's rounding.
    private static (double Phase, long Cell) Split(double cells)
    {
        double whole = Math.Floor(cells);
        double phase = Math.Round(cells - whole, 6);
        return phase >= 1 ? (0, (long)whole + 1) : (phase, (long)whole);
    }
}
