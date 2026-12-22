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
        double top = highest > reference ? plane.AcrossAt(plane.RangeTo(far), highest) : far;
        return (Math.Max(0, near - Math.Min(place, shadow)), Math.Max(0, top - far));
    }

    /// <summary>
    /// Adds rays in front of and behind an image, so that they reach every place between the lowest and the highest that
    /// appears inside it. Both margins are whole ray distances, so the rays of a series stay the same.
    /// </summary>
    /// <param name="frame">The image.</param>
    /// <param name="lowest">Lowest height in the scene's frame.</param>
    /// <param name="highest">Greatest height in the scene's frame.</param>
    public static ImageFrame Aim(ImageFrame frame, double lowest, double highest)
    {
        double near = frame.StartAcrossMetres;
        double far = near + frame.WidthMetres;
        double first = near;
        double last = far;
        foreach (LinePlane plane in new[] { frame.Line(0), frame.Line(frame.Lines - 1) })
        {
            // A ray that meets a place below or above the surface points to one before or behind it.
            double farthest = Math.Min(
                plane.HorizonAcross(0.99), plane.RadarAcross + (FarthestRay * (frame.RadarHeightMetres - frame.ReferenceHeightMetres)));
            first = Math.Min(first, plane.AimAt(plane.RangeTo(near), lowest) ?? near);
            last = Math.Max(last, Math.Min(plane.AimAt(plane.RangeTo(far), highest) ?? farthest, farthest));
        }

        return frame with
        {
            NearMarginMetres = Whole(near - first),
            FarMarginMetres = Whole(last - far),
        };

        double Whole(double margin) => Math.Ceiling(margin / frame.LineSpacingMetres) * frame.LineSpacingMetres;
    }
}
