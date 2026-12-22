using System.Globalization;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>
/// Material of the terrain in cells. A cell takes the last patch that covers its centre. Cells lie at whole multiples
/// of their size from the frame's origin, so two images of a series agree on every place.
/// </summary>
/// <remarks>
/// A square of one material is a single value, whatever its size; any other is divided into four, down to tiles of
/// 16 x 16 cells. So the memory follows the length of the outlines and not the area of the terrain.
/// </remarks>
internal sealed class ClassGrid
{
    private const int TileSide = 16;
    private const int TileCells = TileSide * TileSide;
    private const int TilesPerChunk = 4096;

    // More cells than any scene has on a side, and few enough for exact numbers in a double.
    private const double MostCells = 1L << 50;

    private readonly double _spacing;
    private readonly double _firstColumn;
    private readonly double _firstRow;
    private readonly long _columns;
    private readonly long _rows;
    private readonly long _side;

    // A square is a number: 0 and above is the place of its four quarters in _quarters, below 0 is the complement of a
    // material, or of 256 + the number of a tile.
    private readonly int _root;
    private readonly List<int> _quarters = [];
    private readonly List<byte[]> _chunks = [];
    private int _tiles;

    private ClassGrid(TerrainLayout layout, double spacing, IReadOnlyList<Part> patches, CancellationToken ct)
    {
        _spacing = spacing;
        (_firstColumn, _columns) = Cells(layout.WestMetres, layout.Columns);
        (_firstRow, _rows) = Cells(layout.SouthMetres, layout.Rows);
        _side = TileSide;
        while (_side < Math.Max(_columns, _rows))
        {
            _side *= 2;
        }

        _root = Divide(patches, 0, 0, _side, ct);

        // Cells are counted from the origin; the first one is the one that holds the terrain's edge.
        (double First, long Count) Cells(double edge, int corners)
        {
            double first = Math.Floor(edge / spacing);
            double end = Math.Ceiling((edge + ((corners - 1) * layout.SpacingMetres)) / spacing);
            return (first, (long)Math.Clamp(end - first, 1, MostCells));
        }
    }

    /// <summary>Memory that the cells take.</summary>
    public long SizeBytes => ((long)_quarters.Capacity * sizeof(int)) + ((long)_chunks.Count * TilesPerChunk * TileCells);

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

        var patches = new List<Part>(scene.Surfaces.Length);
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

            patches.Add(new Part((byte)patch.Class, 0, [], Sides(rings)));
        }

        return new ClassGrid(scene.Terrain.Layout, spacing, patches, ct);
    }

    /// <summary>Material at a place of the scene's frame; beyond the edge that of the nearest cell.</summary>
    public SurfaceClass At(double east, double north)
    {
        long column = (long)Math.Clamp(Math.Floor(east / _spacing) - _firstColumn, 0, _columns - 1);
        long row = (long)Math.Clamp(Math.Floor(north / _spacing) - _firstRow, 0, _rows - 1);
        int square = _root;
        for (long half = _side / 2; square >= 0; half /= 2)
        {
            square = _quarters[square + ((row & half) != 0 ? 2 : 0) + ((column & half) != 0 ? 1 : 0)];
        }

        int value = ~square;
        if (value > byte.MaxValue)
        {
            (int chunk, int tile) = Math.DivRem(value - 256, TilesPerChunk);
            value = _chunks[chunk][(tile * TileCells) + ((int)(row % TileSide) * TileSide) + (int)(column % TileSide)];
        }

        return (SurfaceClass)value;
    }

    // A side that runs south opens the area to its east, one that runs north closes it. Holes run the other way round.
    private static List<Side> Sides(IReadOnlyList<PlanePoint>[] rings)
    {
        var sides = new List<Side>(rings.Sum(ring => ring.Count));
        foreach (IReadOnlyList<PlanePoint> ring in rings)
        {
            for (int i = 0; i < ring.Count; i++)
            {
                PlanePoint a = ring[i];
                PlanePoint b = ring[i + 1 < ring.Count ? i + 1 : 0];
                sides.Add(a.NorthMetres > b.NorthMetres ? new Side(b, a, 1) : new Side(a, b, -1));
            }
        }

        return sides;
    }

    // Gives the number of a square. The patches are those that may cover a part of the square around it.
    private int Divide(IReadOnlyList<Part> around, long firstRow, long firstColumn, long side, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (firstRow >= _rows || firstColumn >= _columns)
        {
            return ~(int)SurfaceClass.UnknownGround;
        }

        // From the last patch to the first: below one that covers the whole square nothing is seen.
        var parts = new List<Part>();
        int below = (int)SurfaceClass.UnknownGround;
        for (int i = around.Count - 1; i >= 0; i--)
        {
            Part part = Within(around[i], firstRow, firstColumn, side);
            if (!part.IsEven)
            {
                parts.Add(part);
            }
            else if (part.Depth > 0)
            {
                below = part.Material;
                break;
            }
        }

        if (parts.Count == 0)
        {
            return ~below;
        }

        if (below != (int)SurfaceClass.UnknownGround)
        {
            parts.Add(new Part((byte)below, 1, [], []));
        }

        parts.Reverse();
        if (side == TileSide)
        {
            return Tile(parts, firstRow, firstColumn);
        }

        long half = side / 2;
        int southWest = Divide(parts, firstRow, firstColumn, half, ct);
        int southEast = Divide(parts, firstRow, firstColumn + half, half, ct);
        int northWest = Divide(parts, firstRow + half, firstColumn, half, ct);
        int northEast = Divide(parts, firstRow + half, firstColumn + half, half, ct);
        if (southWest is < 0 and >= ~byte.MaxValue && southWest == southEast && southWest == northWest && southWest == northEast)
        {
            return southWest;
        }

        _quarters.AddRange([southWest, southEast, northWest, northEast]);
        return _quarters.Count - 4;
    }

    // What a patch is within a square. Sides to the west of it only change how deep whole rows lie in the patch.
    private Part Within(Part part, long firstRow, long firstColumn, long side)
    {
        int depth = part.Depth;
        var steps = new List<Step>();
        foreach (Step step in part.Steps)
        {
            Add(step.Row, step.Turn);
        }

        var cutting = new List<Side>();
        foreach (Side line in part.Cutting)
        {
            long from = Math.Max(FirstCentre(line.Low.NorthMetres, _firstRow), firstRow);
            long to = Math.Min(FirstCentre(line.High.NorthMetres, _firstRow), firstRow + side);
            if (from >= to)
            {
                continue;
            }

            // Along a side the columns only rise or only fall.
            (long a, long b) = (Column(line, from), Column(line, to - 1));
            if (Math.Max(a, b) <= firstColumn)
            {
                Add(from, line.Turn);
                Add(to, -line.Turn);
            }
            else if (Math.Min(a, b) < firstColumn + side)
            {
                cutting.Add(line);
            }
        }

        // Where one side ends and the next begins, the two steps cancel out.
        steps.Sort((a, b) => a.Row.CompareTo(b.Row));
        int kept = 0;
        for (int i = 0; i < steps.Count;)
        {
            (long row, int turn) = (steps[i].Row, 0);
            for (; i < steps.Count && steps[i].Row == row; i++)
            {
                turn += steps[i].Turn;
            }

            if (turn != 0)
            {
                steps[kept++] = new Step(row, turn);
            }
        }

        steps.RemoveRange(kept, steps.Count - kept);
        return new Part(part.Material, depth, steps, cutting);

        void Add(long row, int turn)
        {
            if (row <= firstRow)
            {
                depth += turn;
            }
            else if (row < firstRow + side)
            {
                steps.Add(new Step(row, turn));
            }
        }
    }

    private int Tile(List<Part> parts, long firstRow, long firstColumn)
    {
        Span<byte> cells = stackalloc byte[TileCells];
        Span<int> turns = stackalloc int[TileSide];
        cells.Clear();
        foreach (Part part in parts)
        {
            int depth = part.Depth;
            int next = 0;
            for (int row = 0; row < TileSide; row++)
            {
                for (; next < part.Steps.Count && part.Steps[next].Row <= firstRow + row; next++)
                {
                    depth += part.Steps[next].Turn;
                }

                turns.Clear();
                turns[0] = depth;
                foreach (Side line in part.Cutting)
                {
                    if (firstRow + row >= FirstCentre(line.Low.NorthMetres, _firstRow)
                        && firstRow + row < FirstCentre(line.High.NorthMetres, _firstRow))
                    {
                        long column = Math.Max(0, Column(line, firstRow + row) - firstColumn);
                        if (column < TileSide)
                        {
                            turns[(int)column] += line.Turn;
                        }
                    }
                }

                int inside = 0;
                for (int column = 0; column < TileSide; column++)
                {
                    inside += turns[column];
                    if (inside > 0)
                    {
                        cells[(row * TileSide) + column] = part.Material;
                    }
                }
            }
        }

        if (!cells.ContainsAnyExcept(cells[0]))
        {
            return ~cells[0];
        }

        (int chunk, int tile) = Math.DivRem(_tiles, TilesPerChunk);
        if (chunk == _chunks.Count)
        {
            _chunks.Add(new byte[TilesPerChunk * TileCells]);
        }

        cells.CopyTo(_chunks[chunk].AsSpan(tile * TileCells));
        return ~(256 + _tiles++);
    }

    // The first cell of a row that lies east of a side.
    private long Column(Side line, long row)
    {
        double north = (_firstRow + row + 0.5) * _spacing;
        double share = (north - line.Low.NorthMetres) / ((double)line.High.NorthMetres - line.Low.NorthMetres);
        return FirstCentre(line.Low.EastMetres + (share * ((double)line.High.EastMetres - line.Low.EastMetres)), _firstColumn);
    }

    // The first cell whose centre is not before a coordinate. So two patches that share a side share no cell.
    private long FirstCentre(double coordinate, double first) =>
        (long)Math.Clamp(Math.Ceiling((coordinate / _spacing) - 0.5) - first, -1, 2 * MostCells);

    private readonly record struct Side(PlanePoint Low, PlanePoint High, int Turn);

    // From this row on, the whole row lies deeper in the patch by the turn.
    private readonly record struct Step(long Row, int Turn);

    // A patch within a square: how deep its first row lies in it, how that changes, and the sides that cut the square.
    private sealed record Part(byte Material, int Depth, List<Step> Steps, List<Side> Cutting)
    {
        public bool IsEven => Steps.Count == 0 && Cutting.Count == 0;
    }
}
