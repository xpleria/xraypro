namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>
/// For each block of cells of a grid the water shapes that can hold a place in it, in the order given, so that
/// the first one that holds a place is the same as in the whole list.
/// </summary>
internal sealed class WaterIndex
{
    private const int Side = 16;

    private readonly List<(WaterShape Shape, double? Level)>?[] _blocks;
    private readonly int _across;

    internal WaterIndex(
        ElevationGrid grid, Lattice lattice, SourcePlane plane, IReadOnlyList<(WaterShape Shape, double? Level)> water)
    {
        _across = (grid.Columns + Side - 1) / Side;
        _blocks = new List<(WaterShape, double?)>?[(long)_across * ((grid.Rows + Side - 1) / Side)];
        double[] x = [.. Enumerable.Range(0, grid.Columns).Select(lattice.X)];
        double[] y = [.. Enumerable.Range(0, grid.Rows).Select(lattice.Y)];
        var columns = new List<int>();
        var rows = new List<int>();
        foreach ((WaterShape shape, double? level) in water)
        {
            // One cell more on each side: a place between centres finds its shapes in the block of its cell.
            double middle = (shape.West + shape.East) / 2;
            double south = shape.South - grid.SpacingY, north = shape.North + grid.SpacingY;
            double west = shape.West - grid.SpacingX, east = shape.East + grid.SpacingX;
            rows.Clear();
            for (int r = 0; r < y.Length; r++)
            {
                if (y[r] >= south && y[r] <= north && (rows.Count == 0 || rows[^1] != r / Side))
                {
                    rows.Add(r / Side);
                }
            }

            if (rows.Count == 0)
            {
                continue;
            }

            columns.Clear();
            for (int c = 0; c < x.Length; c++)
            {
                double near = plane.Near(x[c], middle);
                if (near >= west && near <= east && (columns.Count == 0 || columns[^1] != c / Side))
                {
                    columns.Add(c / Side);
                }
            }

            foreach (int r in rows)
            {
                foreach (int c in columns)
                {
                    (_blocks[((long)r * _across) + c] ??= []).Add((shape, level));
                }
            }
        }
    }

    /// <summary>The shapes for a cell of the grid and the places next to its centre.</summary>
    internal List<(WaterShape Shape, double? Level)>? At(int column, int row) =>
        _blocks[((long)(row / Side) * _across) + (column / Side)];
}
