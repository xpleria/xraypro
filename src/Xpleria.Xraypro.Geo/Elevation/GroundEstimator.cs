using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>
/// Estimates the ground from a surface model (page 35, "ground/1"). Cells that buildings or woodland touch, and
/// their neighbours, take a low height of the open cells around them. The result of a cell depends on the source
/// and the map only, never on the requested area. It is an estimate, not a ground model.
/// </summary>
internal sealed class GroundEstimator(IElevationSource surface, IMapSource map)
{
    internal const string Method = "ground/1";

    /// <summary>No cell is lower than the lowest one of the source within this many cells: a tile and its neighbours, and the smoothing.</summary>
    internal const int ReachCells = (2 * TileCells) + SeamCells + 1;

    private const int TileCells = 64;
    private const int FirstSearch = 5;
    private const int LastSearch = 20;
    private const int Fewest = 8;
    private const double Share = 0.2;
    private const int SeamCells = 2;

    // One more for the neighbours of a marked cell, and one for rounding at the edge of the window.
    private const int MarginCells = LastSearch + SeamCells + 2;

    private readonly SourcePlane _plane = new(surface.Descriptor.Crs);

    private enum Cell : byte
    {
        Open = 0,
        Water,
        Marked,
    }

    /// <summary>The cells the source answers with for these bounds, with estimated ground.</summary>
    internal async ValueTask<GroundEstimate> EstimateAsync(
        GeoBounds bounds, double spacingMetres, int threads, CancellationToken ct)
    {
        ElevationDescriptor descriptor = surface.Descriptor;
        ElevationGrid answer = await surface.GetElevationAsync(bounds, spacingMetres, ct).ConfigureAwait(false);

        // The rule works on the source's own cells. A coarser answer is made of whole blocks of them.
        GeoPoint middle = _plane.ToGeographic(
            answer.WestX + (answer.SpacingX * (answer.Columns - 1) / 2), answer.SouthY + (answer.SpacingY * (answer.Rows - 1) / 2));
        ElevationGrid own = await surface.GetElevationAsync(
            GeoBounds.From([middle]), descriptor.NativeSpacingMetres, ct).ConfigureAwait(false);
        double marginX = (answer.SpacingX / 2) + (MarginCells * own.SpacingX);
        double marginY = (answer.SpacingY / 2) + (MarginCells * own.SpacingY);
        Field field = await FieldAsync(
            answer.WestX - marginX, answer.SouthY - marginY,
            answer.WestX + ((answer.Columns - 1) * answer.SpacingX) + marginX,
            answer.SouthY + ((answer.Rows - 1) * answer.SpacingY) + marginY, ct).ConfigureAwait(false);

        ElevationGrid grid = field.Grid;
        int blockX = Math.Max(1, (int)Math.Round(answer.SpacingX / grid.SpacingX));
        int blockY = Math.Max(1, (int)Math.Round(answer.SpacingY / grid.SpacingY));
        (int west, int south) = field.Locate(
            answer.WestX - ((blockX - 1) / 2.0 * grid.SpacingX), answer.SouthY - ((blockY - 1) / 2.0 * grid.SpacingY));
        int columns = answer.Columns * blockX, rows = answer.Rows * blockY;

        // The cells of the answer and those whose estimate the smoothing reads.
        int left = Math.Max(0, west - SeamCells), right = Math.Min(grid.Columns, west + columns + SeamCells);
        int bottom = Math.Max(0, south - SeamCells), top = Math.Min(grid.Rows, south + rows + SeamCells);
        float[] heights = grid.Heights.ToArray();
        var wider = new List<(int Column, int Row)>();
        var parallel = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = threads };
        Parallel.For(bottom, Math.Max(bottom, top), parallel, () => new List<(int, int)>(), (row, _, missing) =>
        {
            var near = new List<float>();
            for (int column = left; column < right; column++)
            {
                if (!field.IsMarked(column, row))
                {
                    continue;
                }

                if (field.Around(column, row, near) is float ground)
                {
                    heights[field.At(column, row)] = Math.Min(ground, grid.At(column, row));
                }
                else
                {
                    missing.Add((column, row));
                }
            }

            return missing;
        }, missing =>
        {
            lock (wider)
            {
                wider.AddRange(missing);
            }
        });

        // Too few open cells within reach: the fixed tile of the cell, then the tiles around it.
        var open = new Dictionary<(long, long), ImmutableArray<float>>();
        var ground = new Dictionary<(long, long), float>();
        foreach ((int column, int row) in wider)
        {
            ct.ThrowIfCancellationRequested();
            (long, long) tile = field.Tile(column, row);
            if (!ground.TryGetValue(tile, out float value))
            {
                value = await TileGroundAsync(field.Lattice, tile, open, ct).ConfigureAwait(false);
                ground[tile] = value;
            }

            heights[field.At(column, row)] = float.IsNaN(value) ? float.NaN : Math.Min(value, grid.At(column, row));
        }

        float[] smooth = (float[])heights.Clone();
        Parallel.For(Math.Max(0, south), Math.Max(0, Math.Min(grid.Rows, south + rows)), parallel, row =>
        {
            for (int column = Math.Max(0, west); column < Math.Min(grid.Columns, west + columns); column++)
            {
                if (field.IsMarked(column, row))
                {
                    smooth[field.At(column, row)] = Seam(field, heights, column, row);
                }
            }
        });

        long all = 0, marked = 0, far = 0, none = 0;
        foreach ((int column, int row) in wider)
        {
            if (column >= west && column < west + columns && row >= south && row < south + rows)
            {
                bool empty = float.IsNaN(heights[field.At(column, row)]);
                none += empty ? 1 : 0;
                far += empty ? 0 : 1;
            }
        }

        var result = new float[answer.Columns * answer.Rows];
        var estimated = new bool[result.Length];
        for (int j = 0; j < answer.Rows; j++)
        {
            for (int i = 0; i < answer.Columns; i++)
            {
                double sum = 0;
                int count = 0;
                for (int row = south + (j * blockY); row < south + ((j + 1) * blockY); row++)
                {
                    for (int column = west + (i * blockX); column < west + ((i + 1) * blockX); column++)
                    {
                        if (!field.Holds(column, row))
                        {
                            continue;
                        }

                        float height = smooth[field.At(column, row)];
                        all += float.IsFinite(grid.At(column, row)) ? 1 : 0;
                        marked += field.IsMarked(column, row) ? 1 : 0;
                        estimated[(j * answer.Columns) + i] |= field.IsMarked(column, row);
                        if (float.IsFinite(height))
                        {
                            sum += height;
                            count++;
                        }
                    }
                }

                // As in the tile source: a block is valid if at least half of its cells are.
                result[(j * answer.Columns) + i] =
                    count > 0 && count * 2 >= blockX * blockY ? (float)(sum / count) : float.NaN;
            }
        }

        return new GroundEstimate(
            ElevationGrid.Take(
                descriptor with { Kind = ElevationKind.Ground }, answer.WestX, answer.SouthY,
                answer.SpacingX, answer.SpacingY, answer.Columns, answer.Rows, result),
            estimated, all, marked - far - none, far, none, field.Credits);
    }

    // The mean of the cells within two cells, if one of them is open: that is where the estimate meets the
    // surface. A cell without data, or behind one, is not read, and no cell rises above its own height.
    private static float Seam(Field field, float[] heights, int column, int row)
    {
        float own = heights[field.At(column, row)];
        if (!float.IsFinite(own))
        {
            return own;
        }

        double sum = 0;
        int count = 0;
        bool seam = false;
        for (int dy = -SeamCells; dy <= SeamCells; dy++)
        {
            for (int dx = -SeamCells; dx <= SeamCells; dx++)
            {
                int c = column + dx, r = row + dy;
                if (Usable(c, r) && Usable(column + (dx / 2), row + (dy / 2)))
                {
                    sum += heights[field.At(c, r)];
                    count++;
                    seam |= field.IsOpen(c, r);
                }
            }
        }

        return seam ? Math.Min((float)(sum / count), field.Grid.At(column, row)) : own;

        bool Usable(int c, int r) =>
            field.Holds(c, r) && !field.IsWater(c, r) && float.IsFinite(heights[field.At(c, r)]);
    }

    private async ValueTask<float> TileGroundAsync(
        Lattice lattice, (long X, long Y) tile, Dictionary<(long, long), ImmutableArray<float>> open, CancellationToken ct)
    {
        List<float> heights = [.. await OpenAsync(tile.X, tile.Y).ConfigureAwait(false)];
        if (heights.Count < Fewest)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if ((dx, dy) != (0, 0))
                    {
                        heights.AddRange(await OpenAsync(tile.X + dx, tile.Y + dy).ConfigureAwait(false));
                    }
                }
            }
        }

        return heights.Count < Fewest ? float.NaN : Low(heights);

        async ValueTask<ImmutableArray<float>> OpenAsync(long x, long y)
        {
            if (lattice.Turn != 0)
            {
                long around = (lattice.Turn + TileCells - 1) / TileCells;
                x = ((x % around) + around) % around;
            }

            if (open.TryGetValue((x, y), out ImmutableArray<float> known))
            {
                return known;
            }

            // The centres of the tile's cells, and one cell more on each side for the marks of the neighbours.
            Field field = await FieldAsync(
                ((x * TileCells) + lattice.PhaseX - 1) * lattice.SpacingX, ((y * TileCells) + lattice.PhaseY - 1) * lattice.SpacingY,
                (((x + 1) * TileCells) + lattice.PhaseX) * lattice.SpacingX,
                (((y + 1) * TileCells) + lattice.PhaseY) * lattice.SpacingY, ct).ConfigureAwait(false);
            var found = ImmutableArray.CreateBuilder<float>();
            for (int row = 0; row < field.Grid.Rows; row++)
            {
                for (int column = 0; column < field.Grid.Columns; column++)
                {
                    if (field.IsOpen(column, row) && field.Tile(column, row) == (x, y))
                    {
                        found.Add(field.Grid.At(column, row));
                    }
                }
            }

            return open[(x, y)] = found.ToImmutable();
        }
    }

    private async ValueTask<Field> FieldAsync(double west, double south, double east, double north, CancellationToken ct)
    {
        south = _plane.IsDegrees ? Math.Max(south, -90) : south;
        north = _plane.IsDegrees ? Math.Min(north, 90) : north;
        ElevationGrid grid = await surface.GetElevationAsync(
            _plane.Bounds(west, south, east, north), surface.Descriptor.NativeSpacingMetres, ct).ConfigureAwait(false);

        // Everything that touches a cell of the grid, not only its centre.
        MapData objects = await map.GetFeaturesAsync(
            _plane.Bounds(
                grid.WestX - grid.SpacingX, Math.Max(grid.SouthY - grid.SpacingY, _plane.IsDegrees ? -90 : double.MinValue),
                grid.WestX + (grid.Columns * grid.SpacingX),
                Math.Min(grid.SouthY + (grid.Rows * grid.SpacingY), _plane.IsDegrees ? 90 : double.MaxValue)),
            MapLayers.Buildings | MapLayers.LandCover | MapLayers.Water, ct).ConfigureAwait(false);
        return new Field(grid, _plane, objects);
    }

    // The 20th percentile by nearest rank.
    private static float Low(List<float> heights)
    {
        heights.Sort();
        return heights[(int)Math.Ceiling(heights.Count * Share) - 1];
    }

    /// <summary>A window of the source's own cells and what stands on them.</summary>
    private sealed class Field
    {
        private readonly Cell[] _cells;

        internal Field(ElevationGrid grid, SourcePlane plane, MapData objects)
        {
            Grid = grid;
            Lattice = Lattice.Of(grid);
            Credits = objects.Credits;
            _cells = new Cell[(long)grid.Columns * grid.Rows];
            var raster = new CellRaster(grid, Lattice, plane);
            foreach (WaterBody body in objects.Water)
            {
                raster.Fill(body.Islands.Prepend(body.Outline), false, (column, row) => _cells[At(column, row)] = Cell.Water);
            }

            var touched = new bool[_cells.Length];
            foreach (MapPolygon area in objects.Buildings.Where(b => !HeightRule.Underground(b)).Select(b => b.Area)
                .Concat(objects.Areas.Where(a => a.Class == SurfaceClass.Tree).Select(a => a.Area)))
            {
                raster.Fill(area.Holes.Prepend(area.Outer), true, (column, row) => touched[At(column, row)] = true);
            }

            for (int row = 0; row < grid.Rows; row++)
            {
                for (int column = 0; column < grid.Columns; column++)
                {
                    if (!touched[At(column, row)])
                    {
                        continue;
                    }

                    for (int r = Math.Max(0, row - 1); r <= Math.Min(grid.Rows - 1, row + 1); r++)
                    {
                        for (int c = Math.Max(0, column - 1); c <= Math.Min(grid.Columns - 1, column + 1); c++)
                        {
                            // A house over a river stands on the river's height; open water beside a house stays water.
                            if (_cells[At(c, r)] != Cell.Water || touched[At(c, r)])
                            {
                                _cells[At(c, r)] = Cell.Marked;
                            }
                        }
                    }
                }
            }
        }

        internal ElevationGrid Grid { get; }

        internal Lattice Lattice { get; }

        internal CreditSet Credits { get; }

        internal long At(int column, int row) => ((long)row * Grid.Columns) + column;

        internal bool Holds(int column, int row) => (uint)column < (uint)Grid.Columns && (uint)row < (uint)Grid.Rows;

        // Without a height of the source there is nothing to estimate and nothing to read.
        internal bool IsMarked(int column, int row) =>
            Holds(column, row) && _cells[At(column, row)] == Cell.Marked && float.IsFinite(Grid.At(column, row));

        internal bool IsOpen(int column, int row) =>
            Holds(column, row) && _cells[At(column, row)] == Cell.Open && float.IsFinite(Grid.At(column, row));

        internal bool IsWater(int column, int row) => _cells[At(column, row)] == Cell.Water;

        /// <summary>The cell whose centre is nearest.</summary>
        internal (int Column, int Row) Locate(double x, double y)
        {
            (int column, int row, _, _) = Lattice.Locate(x + (Grid.SpacingX / 2), y + (Grid.SpacingY / 2));
            return (column, row);
        }

        /// <summary>The fixed tile, counted from the zero of the source's system.</summary>
        internal (long X, long Y) Tile(int column, int row)
        {
            long x = Lattice.FirstColumn + column;
            x = Lattice.Turn == 0 ? x : ((x % Lattice.Turn) + Lattice.Turn) % Lattice.Turn;
            return ((long)Math.Floor((double)x / TileCells), (long)Math.Floor((double)(Lattice.FirstRow + row) / TileCells));
        }

        internal float? Around(int column, int row, List<float> near)
        {
            near.Clear();
            for (int reach = 0; reach <= LastSearch; reach++)
            {
                // Only the ring that this step adds.
                for (int dy = -reach; dy <= reach; dy++)
                {
                    int step = Math.Abs(dy) == reach ? 1 : 2 * reach;
                    for (int dx = -reach; dx <= reach; dx += step)
                    {
                        if (IsOpen(column + dx, row + dy))
                        {
                            near.Add(Grid.At(column + dx, row + dy));
                        }
                    }
                }

                if (reach >= FirstSearch && near.Count >= Fewest)
                {
                    return Low(near);
                }
            }

            return null;
        }
    }
}

/// <summary>Estimated ground and how many of the source's own cells got their height in which way.</summary>
/// <param name="Grid">The heights.</param>
/// <param name="Marked">For each height whether a building or woodland touches its cell or a neighbour.</param>
/// <param name="Cells">Cells with a height in the source.</param>
/// <param name="Near">Estimated from open cells within the search.</param>
/// <param name="Far">Estimated from the fixed tiles.</param>
/// <param name="None">Without an estimate, and so without a height.</param>
/// <param name="Credits">Credits of the map.</param>
internal sealed record GroundEstimate(
    ElevationGrid Grid, bool[] Marked, long Cells, long Near, long Far, long None, CreditSet Credits);
