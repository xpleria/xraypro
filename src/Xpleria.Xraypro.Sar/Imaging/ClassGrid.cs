using System.Globalization;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>
/// Material of the terrain, one byte for each cell. A cell takes the last patch that covers its centre. Cells lie at
/// whole multiples of their size from the frame's origin, so two images of a series agree on every place.
/// </summary>
internal sealed class ClassGrid
{
    private readonly double _firstColumn;
    private readonly double _firstRow;
    private readonly double _spacing;
    private readonly int _rows;
    private readonly int _columns;
    private readonly byte[] _classes;

    private ClassGrid(TerrainLayout layout, double spacing)
    {
        _spacing = spacing;
        (_firstColumn, _columns) = Cells(layout.WestMetres, layout.Columns);
        (_firstRow, _rows) = Cells(layout.SouthMetres, layout.Rows);
        _classes = new byte[checked(_rows * _columns)];

        // Cells are counted from the origin; the first one is the one that holds the terrain's edge.
        (double First, int Count) Cells(double edge, int corners)
        {
            double first = Math.Floor(edge / spacing);
            double end = Math.Ceiling((edge + ((corners - 1) * layout.SpacingMetres)) / spacing);
            return (first, checked((int)Math.Max(1, end - first)));
        }
    }

    /// <summary>Draws the patches of a scene in their order, or gives null if there are none.</summary>
    /// <param name="scene">The scene.</param>
    /// <param name="spacing">Side of a cell; the image's pixel spacing.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <exception cref="InvalidRequestException">An outline crosses itself.</exception>
    public static ClassGrid? Create(Scene scene, double spacing, CancellationToken ct)
    {
        if (scene.Surfaces.Length == 0)
        {
            return null;
        }

        var grid = new ClassGrid(scene.Terrain.Layout, spacing);
        for (int i = 0; i < scene.Surfaces.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            SurfacePatch patch = scene.Surfaces[i];
            IReadOnlyList<PlanePoint>[] rings = [patch.Outline, .. patch.Holes];
            if (OutlineCheck.HasCrossing(rings))
            {
                string name = patch.Id?.Value ?? string.Create(CultureInfo.InvariantCulture, $"entry {i} of the list");
                throw Triangulation.Refused(nameof(Scene.Surfaces), name);
            }

            grid.Draw(rings, (byte)patch.Class);
        }

        return grid;
    }

    /// <summary>Material at a place of the scene's frame; beyond the edge that of the nearest cell.</summary>
    public SurfaceClass At(double east, double north)
    {
        int column = (int)Math.Clamp(Math.Floor(east / _spacing) - _firstColumn, 0, _columns - 1);
        int row = (int)Math.Clamp(Math.Floor(north / _spacing) - _firstRow, 0, _rows - 1);
        return (SurfaceClass)_classes[((long)row * _columns) + column];
    }

    // Walks along the row of cell centres. A side that runs south opens the area, one that runs north closes it;
    // holes run the other way round.
    private void Draw(IReadOnlyList<PlanePoint>[] rings, byte value)
    {
        double lowest = rings[0].Min(point => (double)point.NorthMetres);
        double highest = rings[0].Max(point => (double)point.NorthMetres);
        int first = (int)Math.Clamp(FirstCentre(lowest, _firstRow), 0, _rows);
        int end = (int)Math.Clamp(FirstCentre(highest, _firstRow), 0, _rows);
        if (first >= end)
        {
            return;
        }

        var crossings = new List<(double East, int Turn)>[end - first];
        for (int i = 0; i < crossings.Length; i++)
        {
            crossings[i] = [];
        }

        foreach (IReadOnlyList<PlanePoint> ring in rings)
        {
            for (int i = 0; i < ring.Count; i++)
            {
                PlanePoint a = ring[i];
                PlanePoint b = ring[i + 1 < ring.Count ? i + 1 : 0];
                int turn = a.NorthMetres > b.NorthMetres ? 1 : -1;
                (PlanePoint low, PlanePoint high) = turn > 0 ? (b, a) : (a, b);
                int from = (int)Math.Clamp(FirstCentre(low.NorthMetres, _firstRow), first, end);
                int to = (int)Math.Clamp(FirstCentre(high.NorthMetres, _firstRow), first, end);
                for (int row = from; row < to; row++)
                {
                    double north = (_firstRow + row + 0.5) * _spacing;
                    double share = (north - low.NorthMetres) / ((double)high.NorthMetres - low.NorthMetres);
                    crossings[row - first].Add(
                        (low.EastMetres + (share * ((double)high.EastMetres - low.EastMetres)), turn));
                }
            }
        }

        for (int row = first; row < end; row++)
        {
            List<(double East, int Turn)> line = crossings[row - first];
            line.Sort();
            int depth = 0;
            for (int i = 0; i + 1 < line.Count; i++)
            {
                depth += line[i].Turn;
                if (depth > 0)
                {
                    int from = (int)Math.Clamp(FirstCentre(line[i].East, _firstColumn), 0, _columns);
                    int to = (int)Math.Clamp(FirstCentre(line[i + 1].East, _firstColumn), 0, _columns);
                    Array.Fill(_classes, value, (row * _columns) + from, Math.Max(0, to - from));
                }
            }
        }
    }

    // The first cell whose centre is not before a coordinate. So two patches that share a side share no cell.
    private double FirstCentre(double coordinate, double first) => Math.Ceiling((coordinate / _spacing) - 0.5) - first;
}
