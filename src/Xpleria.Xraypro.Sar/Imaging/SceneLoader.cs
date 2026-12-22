using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>Gets the scene of an image with everything around it that affects a pixel.</summary>
internal static class SceneLoader
{
    /// <summary>How often the heights are asked for before the request is refused (start value).</summary>
    public const int MostRounds = 8;

    /// <summary>Loads the scene.</summary>
    /// <param name="source">Gives the scene.</param>
    /// <param name="placement">Where the image lies.</param>
    /// <param name="area">The area of the request, with time and series.</param>
    /// <param name="reflection">Greatest distance over which a reflection is followed.</param>
    /// <param name="border">Border that finished pixels need.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <exception cref="InvalidRequestException">The heights around the area have no bounds that hold, or the scene lies elsewhere.</exception>
    public static async Task<Scene> LoadAsync(
        ISceneSource source, ImagePlacement placement, SarArea area, double reflection, double border, CancellationToken ct)
    {
        SarSeries series = area.Series;
        GeoPoint anchor = series.Geometry.Anchor;
        var frame = new LocalFrame(
            new GeoPosition(anchor.LatitudeDegrees, anchor.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
        SceneFootprint requested = SceneFootprint.FromQuad(placement.Outline(border));

        double lowest = series.Geometry.ReferenceHeightMetres;
        double highest = lowest;
        GeoBounds loaded = placement.Loaded(lowest, highest, reflection, border);
        for (int round = 0; round < MostRounds; round++)
        {
            SceneRequest request = Request(loaded);
            HeightExtent extent = await source.GetHeightExtentAsync(request, ct).ConfigureAwait(false);
            if (!(double.IsFinite(extent.LowestGroundMetres) && double.IsFinite(extent.HighestTopMetres)
                && extent.LowestGroundMetres <= extent.HighestGroundMetres && extent.HighestGroundMetres <= extent.HighestTopMetres))
            {
                throw new InvalidRequestException(
                    nameof(SarRequest.Area), "height bounds in order are expected from the scene source.");
            }

            // Bounds only grow, so the rounds cannot swing between two areas.
            lowest = Math.Min(lowest, extent.LowestGroundMetres);
            highest = Math.Max(highest, extent.HighestTopMetres);
            GeoBounds needed = placement.Loaded(lowest, highest, reflection, border);
            if (loaded.Contains(new GeoPoint(needed.SouthDegrees, needed.WestDegrees))
                && loaded.Contains(new GeoPoint(needed.NorthDegrees, needed.EastDegrees)))
            {
                Scene scene = await source.GetSceneAsync(request, ct).ConfigureAwait(false);
                return scene.Frame.Origin == frame.Origin
                    ? scene
                    : throw new InvalidRequestException(
                        nameof(SarRequest.Area), "a scene whose frame has its origin at the anchor of the series, at height 0, is expected.");
            }

            loaded = needed;
        }

        throw new InvalidRequestException(nameof(SarRequest.Area), string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"the heights around it, now from {lowest:0} to {highest:0} m, still grow with the margins after {MostRounds} rounds."));

        SceneRequest Request(GeoBounds bounds) => new()
        {
            Frame = frame,
            RequestedArea = requested,
            LoadedArea = bounds,
            SmallestDetailMetres = placement.Grid.PixelSpacingMetres,
            Time = series.Geometry.Radar.Time,
            SurfacePolicy = series.Scene.SurfacePolicy,
            RequiredTerrain = series.Scene.Terrain,
        };
    }
}
