using System.Numerics;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>
/// The greatest height that a first ray of each image line can meet. Such a ray stays in the plane of its line, so a mast
/// matters only to the lines whose planes it crosses.
/// </summary>
internal static class LineTops
{
    // A ray is made of float numbers, so it lies a little beside its plane: by rounding its start, its direction and the
    // directions of the image, each at most 2^-24 of the greatest coordinate. This is more than all of them together.
    private const double Rounding = 1.0 / (1 << 21);

    /// <summary>Finds the heights. Each is an upper bound: too great costs time, too small would lose pixels.</summary>
    /// <param name="mesh">The scene.</param>
    /// <param name="frame">The image.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>One height in the scene's frame for every line, starting with those of the rows before the image.</returns>
    public static double[] Of(SceneMesh mesh, ImageFrame frame, CancellationToken ct)
    {
        int before = frame.BorderRows * ImageFrame.Density;
        var tops = new double[frame.Lines + (2 * before)];
        Array.Fill(tops, mesh.LowestMetres);
        (double sine, double cosine) = Trigonometry.SinCos(frame.LookDirectionDegrees * Math.PI / 180);
        double first = frame.Line(-before).Along;
        double beside = Beside(frame, first, first + (tops.Length * frame.LineSpacingMetres));
        Triangles(mesh.Geometry, tops, sine, cosine, first, frame.LineSpacingMetres, beside, ct);
        Terrain(mesh.Geometry.Terrain!, tops, sine, cosine, first, frame.LineSpacingMetres, beside, ct);
        return tops;
    }

    // How far beside a line a place can lie that its rays meet: one line, or more if the lines are very close together.
    // The rays run from the radar at the farthest to the last place that one points to.
    private static double Beside(ImageFrame frame, double first, double last)
    {
        double across = Math.Max(
            Math.Abs(frame.RadarAcrossMetres), Math.Abs(frame.StartAcrossMetres + frame.WidthMetres + frame.FarMarginMetres));
        double along = Math.Max(Math.Abs(first), Math.Abs(last));
        return Math.Max(frame.LineSpacingMetres, (across + along) * Rounding);
    }

    private static void Triangles(
        RayGeometry geometry, double[] tops, double sine, double cosine, double first, double spacing, double beside,
        CancellationToken ct)
    {
        ReadOnlySpan<Vector3> vertices = geometry.Vertices.Span;
        ReadOnlySpan<uint> indices = geometry.Indices.Span;
        double lines = beside / spacing;
        for (int i = 0; i < indices.Length; i += 3)
        {
            if (i % 98304 == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            (double low, double high, double top) = (double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
            foreach (uint index in indices.Slice(i, 3))
            {
                Vector3 vertex = vertices[(int)index];
                double line = ((vertex.X * cosine) - (vertex.Y * sine) - first) / spacing;
                (low, high, top) = (Math.Min(low, line), Math.Max(high, line), Math.Max(top, vertex.Z));
            }

            int from = (int)Math.Clamp(Math.Ceiling(low - lines), 0, tops.Length);
            int end = (int)Math.Clamp(Math.Floor(high + lines) + 1, 0, tops.Length);
            for (int line = from; line < end; line++)
            {
                tops[line] = Math.Max(tops[line], top);
            }
        }
    }

    // Collects the corners in strips along the path, at least as wide as a cell. A line that crosses a cell has all its
    // corners within the cell's extent, so it takes the few strips that lie there.
    private static void Terrain(
        HeightField terrain, double[] tops, double sine, double cosine, double first, double spacing, double beside,
        CancellationToken ct)
    {
        double cell = terrain.Spacing;
        double width = Math.Max(cell, spacing);
        double extent = (Math.Abs(sine) + Math.Abs(cosine)) * cell;
        double origin = (terrain.Origin.X * cosine) - (terrain.Origin.Y * sine);
        double toEast = cell * cosine;
        double toNorth = -cell * sine;
        double start = origin + Math.Min(0, terrain.Columns * toEast) + Math.Min(0, terrain.Rows * toNorth);
        double length = (terrain.Columns * Math.Abs(toEast)) + (terrain.Rows * Math.Abs(toNorth));
        var strips = new float[(int)(length / width) + 2];
        Array.Fill(strips, float.NegativeInfinity);
        ReadOnlySpan<float> heights = terrain.Heights.Span;
        int corners = terrain.Columns + 1;
        for (int row = 0; row <= terrain.Rows; row++)
        {
            ct.ThrowIfCancellationRequested();
            ReadOnlySpan<float> values = heights.Slice(row * corners, corners);
            double at = (origin + (row * toNorth) - start) / width;
            double step = toEast / width;
            for (int column = 0; column < values.Length; column++)
            {
                // The rounding can give a little less than 0. A comparison with NaN, a height without data, is false.
                int strip = (int)Math.Max(0, at + (column * step));
                if (values[column] > strips[strip])
                {
                    strips[strip] = values[column];
                }
            }
        }

        double reach = extent + beside;
        for (int line = 0; line < tops.Length; line++)
        {
            double along = first + (line * spacing) - start;
            int from = (int)Math.Clamp(Math.Floor((along - reach) / width), 0, strips.Length);
            int end = (int)Math.Clamp(Math.Floor((along + reach) / width) + 1, 0, strips.Length);
            for (int strip = from; strip < end; strip++)
            {
                tops[line] = Math.Max(tops[line], strips[strip]);
            }
        }
    }
}
