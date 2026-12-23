using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>Finds the cells of a source window that an area holds or touches.</summary>
internal sealed class CellRaster(ElevationGrid grid, Lattice lattice, SourcePlane plane)
{
    private readonly List<(int Row, double At)> _crossings = [];

    /// <summary>
    /// Calls for each cell whose centre lies in the area, and with touching also for each cell that its outline
    /// passes through. A cell may be called more than once.
    /// </summary>
    internal void Fill(IEnumerable<ImmutableArray<GeoPoint>> rings, bool touching, Action<int, int> cell)
    {
        _crossings.Clear();
        double middle = grid.WestX + (grid.SpacingX * (grid.Columns - 1) / 2);
        double? reference = null;
        foreach (ImmutableArray<GeoPoint> ring in rings)
        {
            if (ring.IsDefaultOrEmpty)
            {
                continue;
            }

            // The whole area lies on one side of the 180 degree meridian, the window's.
            reference ??= plane.Near(plane.ToSource(ring[0]).X, middle);
            (double X, double Y) last = Cells(ring[^1], reference.Value);
            foreach (GeoPoint point in ring)
            {
                (double X, double Y) next = Cells(point, reference.Value);
                Edge(last, next, touching, cell);
                last = next;
            }
        }

        // Between each two crossings of a row of centres lies the inside.
        _crossings.Sort();
        for (int i = 0; i + 1 < _crossings.Count; i += 2)
        {
            int from = (int)Math.Max(0, Math.Ceiling(_crossings[i].At));
            int to = (int)Math.Min(grid.Columns - 1, Math.Floor(_crossings[i + 1].At));
            for (int column = from; column <= to; column++)
            {
                cell(column, _crossings[i].Row);
            }
        }
    }

    // In cells of the window; whole numbers are centres.
    private (double X, double Y) Cells(GeoPoint point, double reference)
    {
        (double x, double y) = plane.ToSource(point);
        x = plane.Near(x, reference);
        double column = (x / grid.SpacingX) - lattice.PhaseX - lattice.FirstColumn;
        return (column, (y / grid.SpacingY) - lattice.PhaseY - lattice.FirstRow);
    }

    private void Edge((double X, double Y) a, (double X, double Y) b, bool touching, Action<int, int> cell)
    {
        if (a.Y > b.Y)
        {
            (a, b) = (b, a);
        }

        double slope = b.Y > a.Y ? (b.X - a.X) / (b.Y - a.Y) : 0;
        for (int row = (int)Math.Max(0, Math.Ceiling(a.Y)); row <= grid.Rows - 1 && row < b.Y; row++)
        {
            _crossings.Add((row, a.X + ((row - a.Y) * slope)));
        }

        if (!touching)
        {
            return;
        }

        int last = (int)Math.Min(grid.Rows - 1, Math.Floor(b.Y + 0.5));
        for (int row = (int)Math.Max(0, Math.Floor(a.Y + 0.5)); row <= last; row++)
        {
            // The piece of the edge within the row of cells.
            double from = a.X, to = b.X;
            if (b.Y > a.Y)
            {
                from = a.X + ((Math.Max(a.Y, row - 0.5) - a.Y) * slope);
                to = a.X + ((Math.Min(b.Y, row + 0.5) - a.Y) * slope);
            }

            int right = (int)Math.Min(grid.Columns - 1, Math.Floor(Math.Max(from, to) + 0.5));
            for (int column = (int)Math.Max(0, Math.Floor(Math.Min(from, to) + 0.5)); column <= right; column++)
            {
                cell(column, row);
            }
        }
    }
}
