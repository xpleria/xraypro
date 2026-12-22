namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>How far around an image the scene and the rays must reach.</summary>
internal static class SceneMargins
{
    /// <summary>
    /// What must be loaded in front of and behind an area. Distances count on the ground from the point below the
    /// radar, heights from mean sea level.
    /// </summary>
    /// <param name="near">Distance of the near edge.</param>
    /// <param name="far">Distance of the far edge.</param>
    /// <param name="radar">Height of the radar.</param>
    /// <param name="reference">Height of the reference surface.</param>
    /// <param name="lowest">Lowest ground in and around the area.</param>
    /// <param name="highest">Highest top in and around it.</param>
    public static (double Near, double Far) Around(
        double near, double far, double radar, double reference, double lowest, double highest)
    {
        // The shadow of a top ends at the near edge, or low ground appears there although it lies nearer.
        double height = highest - lowest;
        double shadow = height * near / (radar - lowest);
        double place = PlaceSeenAt(near, radar - reference, Math.Min(0, lowest - reference));
        return (Math.Min(near, Math.Max(shadow, near - place)), height * (radar - lowest) / far);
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
        double radar = frame.RadarHeightMetres - frame.ReferenceHeightMetres;
        double near = frame.StartAcrossMetres - frame.RadarAcrossMetres;
        double far = near + frame.WidthMetres;

        // The surface is highest at the origin and lowest at the far corners of the image.
        LinePlane[] edges = [frame.Line(0), frame.Line(frame.Lines - 1)];
        double[] ends = [frame.StartAcrossMetres, frame.StartAcrossMetres + frame.WidthMetres];
        double surface = edges.Min(edge => ends.Min(edge.SurfaceUp));
        double low = Math.Min(0, lowest - frame.ReferenceHeightMetres);
        double high = Math.Max(0, highest - surface);

        // A ray that meets a place below or above the surface points to one before or behind it.
        double first = PlaceSeenAt(near, radar, low) * radar / (radar - low);
        double horizon = Math.Min(Math.Sqrt(2 * frame.EarthRadiusMetres * radar) * 0.99, radar * 57);
        double last = high < radar ? Math.Min(PlaceSeenAt(far, radar, high) * radar / (radar - high), horizon) : horizon;
        return frame with
        {
            NearMarginMetres = Whole(near - first),
            FarMarginMetres = Whole(last - far),
        };

        double Whole(double margin) => Math.Ceiling(Math.Max(0, margin) / frame.LineSpacingMetres) * frame.LineSpacingMetres;
    }

    // Where a place of some height lies that has the same distance from the radar as one on the reference surface.
    private static double PlaceSeenAt(double distance, double radar, double height) =>
        Math.Sqrt(Math.Max(0, (distance * distance) + (2 * radar * height) - (height * height)));
}
