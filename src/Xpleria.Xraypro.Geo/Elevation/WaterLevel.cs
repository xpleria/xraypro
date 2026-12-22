using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>Level of a standing water body from one source (page 35, step 2).</summary>
internal static class WaterLevel
{
    private const double PieceMetres = 200;
    private const long MedianSamples = 4_000_000;

    internal static async ValueTask<double?> FindAsync(
        IElevationSource source, SourcePlane plane, WaterShape shape, IReadOnlyList<WaterShape> neighbours,
        CancellationToken ct)
    {
        foreach (double reach in (double[])[10, 50, 200])
        {
            List<float> shore = await ShoreAsync(source, plane, shape, neighbours, reach, ct).ConfigureAwait(false);
            if (shore.Count > 0)
            {
                // The 10th percentile by nearest rank.
                shore.Sort();
                return shore[(int)Math.Ceiling(shore.Count * 0.1) - 1];
            }
        }

        List<float> water = await WaterAsync(source, plane, shape, ct).ConfigureAwait(false);
        if (water.Count == 0)
        {
            return null;
        }

        water.Sort();
        return water[(water.Count - 1) / 2];
    }

    // Heights of the land cells within the reach of the shoreline, each once.
    private static async ValueTask<List<float>> ShoreAsync(
        IElevationSource source, SourcePlane plane, WaterShape shape, IReadOnlyList<WaterShape> neighbours,
        double reach, CancellationToken ct)
    {
        var seen = new HashSet<(long, long)>();
        var heights = new List<float>();
        foreach ((double x1, double y1, double x2, double y2) in shape.Edges)
        {
            (double mx, double my) = plane.MetresPerUnit((y1 + y2) / 2);
            double length = Math.Sqrt(Square((x2 - x1) * mx) + Square((y2 - y1) * my));
            int pieces = Math.Max(1, (int)Math.Ceiling(length / PieceMetres));
            for (int piece = 0; piece < pieces; piece++)
            {
                ct.ThrowIfCancellationRequested();
                double ax = x1 + ((x2 - x1) * piece / pieces), ay = y1 + ((y2 - y1) * piece / pieces);
                double bx = x1 + ((x2 - x1) * (piece + 1) / pieces), by = y1 + ((y2 - y1) * (piece + 1) / pieces);
                ElevationGrid grid = await source.GetElevationAsync(
                    plane.Bounds(
                        Math.Min(ax, bx) - (reach / mx), Math.Min(ay, by) - (reach / my),
                        Math.Max(ax, bx) + (reach / mx), Math.Max(ay, by) + (reach / my)),
                    source.Descriptor.NativeSpacingMetres, ct).ConfigureAwait(false);
                for (int row = 0; row < grid.Rows; row++)
                {
                    for (int column = 0; column < grid.Columns; column++)
                    {
                        double x = plane.Near(grid.WestX + (column * grid.SpacingX), ax);
                        double y = grid.SouthY + (row * grid.SpacingY);
                        float height = grid.At(column, row);
                        if (float.IsFinite(height)
                            && Distance((x - ax) * mx, (y - ay) * my, (bx - ax) * mx, (by - ay) * my) <= reach
                            && !shape.Contains(x, y)
                            && !neighbours.Any(other => other.Contains(x, y))
                            && seen.Add(((long)Math.Round(x / grid.SpacingX * 2), (long)Math.Round(y / grid.SpacingY * 2))))
                        {
                            heights.Add(height);
                        }
                    }
                }
            }
        }

        return heights;
    }

    // Only for a body without any height at its shore. A very large one is sampled at a fixed step.
    private static async ValueTask<List<float>> WaterAsync(
        IElevationSource source, SourcePlane plane, WaterShape shape, CancellationToken ct)
    {
        (double mx, double my) = plane.MetresPerUnit((shape.South + shape.North) / 2);
        double width = (shape.East - shape.West) * mx, height = (shape.North - shape.South) * my;
        double step = Math.Max(source.Descriptor.NativeSpacingMetres, Math.Sqrt(width * height / MedianSamples));
        const double StripMetres = 1000;
        var heights = new List<float>();
        int strips = Math.Max(1, (int)Math.Ceiling(height / StripMetres));
        for (int strip = 0; strip < strips; strip++)
        {
            double south = shape.South + ((shape.North - shape.South) * strip / strips);
            double north = shape.South + ((shape.North - shape.South) * (strip + 1) / strips);
            GeoBounds bounds = plane.Bounds(shape.West, south, shape.East, north);
            ElevationGrid grid = await source.GetElevationAsync(bounds, step, ct).ConfigureAwait(false);
            for (int row = 0; row < grid.Rows; row++)
            {
                double y = grid.SouthY + (row * grid.SpacingY);
                if (y < south || (y >= north && strip < strips - 1))
                {
                    continue;
                }

                for (int column = 0; column < grid.Columns; column++)
                {
                    float value = grid.At(column, row);
                    if (float.IsFinite(value) && shape.Contains(grid.WestX + (column * grid.SpacingX), y))
                    {
                        heights.Add(value);
                    }
                }
            }
        }

        return heights;
    }

    // Distance from the point to the segment from the origin to (bx, by).
    private static double Distance(double x, double y, double bx, double by)
    {
        double length = (bx * bx) + (by * by);
        double along = length > 0 ? Math.Clamp(((x * bx) + (y * by)) / length, 0, 1) : 0;
        return Math.Sqrt(Square(x - (along * bx)) + Square(y - (along * by)));
    }

    private static double Square(double value) => value * value;
}
