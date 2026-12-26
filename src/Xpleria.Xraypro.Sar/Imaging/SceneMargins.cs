namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>How far around an image the scene and the rays must reach.</summary>
internal static class SceneMargins
{
    // Rays end this many radar heights away, about one degree below the horizontal.
    private const double FarthestRay = 57;

    /// <summary>What must be loaded in front of and behind an area, in the plane of one line.</summary>
    /// <param name="plane">The plane.</param>
    /// <param name="near">Across of the near edge on the reference surface.</param>
    /// <param name="far">Across of the far edge.</param>
    /// <param name="reference">Height of the reference surface above sea level.</param>
    /// <param name="lowest">Lowest ground in and around the area, above sea level.</param>
    /// <param name="highest">Highest top in and around it.</param>
    public static (double Near, double Far) Around(
        in LinePlane plane, double near, double far, double reference, double lowest, double highest)
    {
        // Low ground appears at the near edge although it lies in front of it, and a top still nearer can shadow it.
        double low = Math.Min(lowest, reference);
        double place = low < reference ? plane.AcrossAt(plane.RangeTo(near), low) : near;
        double shadow = highest > low ? plane.AcrossBefore(place, low, highest) : place;
        double top = highest > reference ? plane.FarthestAt(plane.RangeTo(far), highest) : far;
        return (Math.Max(0, near - Math.Min(place, shadow)), Math.Max(0, top - far));
    }

    /// <summary>
    /// Adds rays in front of and behind an image, so that they reach every place between the lowest and the highest that
    /// appears inside it. Both margins are whole ray distances, and the line that needs most gives them for all: on the
    /// curved Earth that can be one in the middle. The lines of the rows before and after the image count too.
    /// </summary>
    /// <param name="frame">The image.</param>
    /// <param name="lowest">Lowest height in the scene's frame.</param>
    /// <param name="highest">Greatest height in the scene's frame.</param>
    /// <param name="ct">Cancels the work.</param>
    public static ImageFrame Aim(ImageFrame frame, double lowest, double highest, CancellationToken ct = default)
    {
        double near = frame.StartAcrossMetres;
        double far = near + frame.WidthMetres;
        double first = near;
        double last = far;
        bool cut = false;
        int border = frame.BorderRows * ImageFrame.Density;
        for (int line = -border; line < frame.Lines + border; line++)
        {
            if (line % 4096 == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            (double before, double behind, bool isCut) = Targets(frame, frame.Line(line), near, far, lowest, highest);
            cut |= isCut;
            (first, last) = (Math.Min(first, before), Math.Max(last, behind));
        }

        return frame with
        {
            NearMarginMetres = Whole(near - first),
            FarMarginMetres = Whole(last - far),
            CutsTops = cut,
        };

        double Whole(double margin) => Math.Ceiling(margin / frame.LineSpacingMetres) * frame.LineSpacingMetres;
    }

    /// <summary>The rays of a line that reach every place that appears in a part of it, and one more at each end.</summary>
    /// <param name="aimed">An image with its margins.</param>
    /// <param name="line">The line.</param>
    /// <param name="near">Across where the part starts, inside the image.</param>
    /// <param name="far">Across where it ends.</param>
    /// <param name="lowest">Lowest height in the scene's frame.</param>
    /// <param name="highest">Greatest height in the scene's frame.</param>
    public static (int First, int End) Section(
        ImageFrame aimed, int line, double near, double far, double lowest, double highest)
    {
        (double first, double last, _) = Targets(aimed, aimed.Line(line), near, far, lowest, highest);
        double start = aimed.TargetAcross(0);
        int rays = aimed.RaysPerLine;
        int from = (int)Math.Clamp(Math.Floor((first - start) / aimed.LineSpacingMetres) - 1, 0, rays - 1);
        int end = (int)Math.Clamp(Math.Ceiling((last - start) / aimed.LineSpacingMetres) + 2, from + 1, rays);
        return (from, end);
    }

    // Where the first and the last ray must point. A ray that meets a place below or above the reference surface points
    // to one before or behind it. Rays that would have to point too close to the horizon are cut off.
    private static (double First, double Last, bool IsCut) Targets(
        ImageFrame frame, in LinePlane plane, double near, double far, double lowest, double highest)
    {
        double farthest = Math.Min(
            plane.HorizonAcross(0.99), plane.RadarAcross + (FarthestRay * (frame.RadarHeightMetres - frame.ReferenceHeightMetres)));
        double first = Math.Min(near, plane.AimAt(plane.RangeTo(near), lowest) ?? near);
        double top = plane.AimAt(plane.RangeTo(far), highest) ?? double.PositiveInfinity;
        return (first, Math.Max(far, Math.Min(top, farthest)), top > farthest);
    }
}
