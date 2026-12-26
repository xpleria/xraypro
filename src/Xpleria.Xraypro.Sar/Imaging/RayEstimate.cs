using System.Globalization;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>The number of rays that an image is expected to need.</summary>
internal static class RayEstimate
{
    // Rays of all kinds for each first ray: edges of objects, reflections and their ways back. Measured 1.65 on an invented
    // town with 741 buildings per square kilometre (start value).
    private const double AllPerFirst = 1.7;

    // The slopes of this many places are enough for a mean.
    private const int Places = 250_000;

    /// <summary>For level ground, without the scene.</summary>
    public static long OnLevelGround(ImageFrame frame) => Whole(FirstRays(frame) * AllPerFirst);

    /// <summary>With the slopes of the scene. Reflections are assumed to grow with them, which is on the high side.</summary>
    /// <returns>The rays, and what they would be at most if the hits lay in different triangles, as with large pixels.</returns>
    public static (long Rays, long Coarser) On(HeightField terrain, ImageFrame frame, CancellationToken ct)
    {
        double first = FirstRays(frame) * AllPerFirst;
        (double factor, double greatest) = SlopeFactor(terrain, frame, ct);
        return (Whole(first * factor), Whole(first * greatest));
    }

    /// <summary>
    /// Rays for each first ray that slopes cause by halving. On ground that falls away from the radar the hits lie
    /// farther apart, see <see cref="LineTracer"/>.
    /// </summary>
    /// <returns>The factor, and the one for pixels much larger than the cells of the terrain.</returns>
    public static (double Factor, double Greatest) SlopeFactor(HeightField terrain, ImageFrame frame, CancellationToken ct)
    {
        ReadOnlySpan<float> heights = terrain.Heights.Span;
        int corners = terrain.Columns + 1;
        int step = (int)Math.Max(1, Math.Sqrt((double)terrain.Rows * terrain.Columns / Places));
        (double sine, double cosine) = Trigonometry.SinCos(frame.LookDirectionDegrees * Math.PI / 180);
        LinePlane plane = frame.Line(frame.Lines / 2);
        double first = 0;
        double all = 0;
        double greatest = 0;
        for (int row = 0; row < terrain.Rows; row += step)
        {
            ct.ThrowIfCancellationRequested();
            for (int column = 0; column < terrain.Columns; column += step)
            {
                int at = (row * corners) + column;
                double east = terrain.Origin.X + (column * (double)terrain.Spacing);
                double north = terrain.Origin.Y + (row * (double)terrain.Spacing);
                double across = (east * sine) + (north * cosine);
                double along = (east * cosine) - (north * sine);
                if (across < frame.StartAcrossMetres || across > frame.StartAcrossMetres + frame.WidthMetres
                    || along < frame.StartAlongMetres || along > frame.StartAlongMetres + (frame.Rows * frame.SpacingMetres))
                {
                    continue;
                }

                // How much the ground rises away from the radar, and how much the beam falls, for each metre.
                double rise = (((heights[at + 1] - heights[at]) * sine) + ((heights[at + corners] - heights[at]) * cosine))
                    / terrain.Spacing;
                double fall = (plane.RadarUp - heights[at]) / (across - plane.RadarAcross);

                // Ground that falls faster than the beam is in shadow. A height without data gives NaN.
                if (!(fall + rise > 0) || !(fall > 0))
                {
                    continue;
                }

                double rays = (fall + rise) / fall;
                double apart = Math.Max(0, 1 - (rise * fall)) / rays / ImageFrame.Density;
                double halvings = apart <= 1 ? 0 : Math.Min(LineTracer.MostHalvings, Math.Ceiling(Math.Log2(apart)));

                // Two hits in one triangle are one surface, however far apart they are.
                double different = Math.Min(1, 2 * frame.LineSpacingMetres / rays / terrain.Spacing);
                first += rays;
                double more = Math.Pow(2, halvings) - 1;
                all += rays * (1 + (more * different));
                greatest += rays * (1 + more);
            }
        }

        return first > 0 ? (all / first, greatest / first) : (1, 1);
    }

    /// <summary>
    /// Most times that a first ray is traced, as a mean of all: once in each layer that its line needs, see
    /// <see cref="LineTracer.LayersUpTo"/>. A ray that hits something above the lowest layer is traced less often.
    /// </summary>
    /// <param name="frame">The image.</param>
    /// <param name="highest">Greatest height of the scene, for a frame without a height for each line.</param>
    public static double MostLayers(ImageFrame frame, double highest)
    {
        int border = frame.BorderRows * ImageFrame.Density;
        (double rays, double traced) = (0, 0);
        for (int line = -border; line < frame.Lines + border; line++)
        {
            (int first, int end) = frame.RaysOf(line);
            rays += end - first;
            traced += (double)(end - first) * LineTracer.LayersUpTo(frame, frame.Tops?[line + border] ?? highest);
        }

        return rays > 0 ? traced / rays : 1;
    }

    private static double FirstRays(ImageFrame frame)
    {
        int border = frame.BorderRows * ImageFrame.Density;
        double rays = 0;
        for (int line = -border; line < frame.Lines + border; line++)
        {
            (int first, int end) = frame.RaysOf(line);
            rays += end - first;
        }

        return rays;
    }

    private static long Whole(double rays) => (long)Math.Ceiling(rays);
}

/// <summary>
/// Counts the rays of one image, for all its threads. The whole number does not depend on how the work is divided, so
/// an image is either always stopped or never.
/// </summary>
/// <param name="most">Most rays allowed.</param>
/// <param name="rows">Rows of the image.</param>
/// <param name="used">Rays that were traced before.</param>
internal sealed class RayBudget(long most, int rows, long used = 0)
{
    private long _used = used;
    private int _finished;

    /// <summary>Notes rows that are handed over.</summary>
    public void Finish(int count) => Interlocked.Add(ref _finished, count);

    /// <summary>Takes rays before they are traced.</summary>
    /// <exception cref="RequestTooLargeException">There are none left.</exception>
    public void Take(int rays)
    {
        if (Interlocked.Add(ref _used, rays) > most)
        {
            throw new RequestTooLargeException(string.Create(
                CultureInfo.InvariantCulture,
                $"The image needs more than the {most} rays allowed; {100.0 * Volatile.Read(ref _finished) / rows:0} % of it was finished. A coarser pixel needs fewer."));
        }
    }
}
