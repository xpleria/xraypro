using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Moving;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>Gets the scene of an image with everything around it that affects a pixel.</summary>
internal static class SceneLoader
{
    /// <summary>How often the heights are asked for at most (start value).</summary>
    public const int MostRounds = 8;

    /// <summary>Another question is worth it only if the area became smaller than this share of it (start value).</summary>
    public const double WorthAnotherRound = 0.9;

    /// <summary>
    /// Loads the scene. The area starts as the widest that can matter and shrinks with the heights in it. So each area on
    /// the way holds everything that affects a pixel, and it does not matter after which round this ends. The other way
    /// round, from the image outwards, a building in front of level ground would never be seen.
    /// </summary>
    /// <param name="source">Gives the scene.</param>
    /// <param name="placement">Where the image lies.</param>
    /// <param name="area">The area of the request, with time and series.</param>
    /// <param name="reflection">Greatest distance over which a reflection is followed.</param>
    /// <param name="border">Border that finished pixels need.</param>
    /// <param name="find">Finds the vehicles of an area; null means that there are none.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <exception cref="InvalidRequestException">The bounds of the heights are not in order, or the scene lies elsewhere.</exception>
    /// <exception cref="DataUnavailableException">The scene stands on another terrain than the series.</exception>
    public static async Task<(Scene Scene, FoundVehicles? Vehicles)> LoadAsync(
        ISceneSource source, ImagePlacement placement, SarArea area, double reflection, double border,
        Func<GeoBounds, Task<FoundVehicles>>? find, CancellationToken ct)
    {
        SarSeries series = area.Series;
        GeoPoint anchor = series.Geometry.Anchor;
        var frame = new LocalFrame(
            new GeoPosition(anchor.LatitudeDegrees, anchor.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
        SceneFootprint requested = SceneFootprint.FromQuad(placement.Outline(border));

        // Vehicles are not in the heights of the source. One that reaches higher than expected matters from farther away,
        // and there may be more like it.
        double room = find is null ? 0 : WaitingVehicles.RoomMetres;
        double vehicleTop = double.NegativeInfinity;
        (GeoBounds loaded, double highestTop) = await ShrinkAsync(room, vehicleTop).ConfigureAwait(false);
        FoundVehicles? vehicles = null;
        while (find is not null)
        {
            vehicles = await find(loaded).ConfigureAwait(false);
            (double height, double top) = WaitingVehicles.Reach(vehicles.Waiting);
            if (height <= room && top <= highestTop)
            {
                break;
            }

            (room, vehicleTop) = (Math.Max(room, height), Math.Max(vehicleTop, top));
            (loaded, highestTop) = await ShrinkAsync(room, vehicleTop).ConfigureAwait(false);
        }

        Scene scene = await source.GetSceneAsync(Request(loaded), ct).ConfigureAwait(false);
        if (series.Scene.Terrain is TerrainOrigin required && scene.Report.Terrain != required)
        {
            TerrainOrigin given = scene.Report.Terrain;
            throw new DataUnavailableException(
                required.SourceId,
                $"the scene stands on the terrain {given.SourceId} {given.DatasetVersion}, not on that of the series, {required.DatasetVersion}.",
                false);
        }

        return scene.Frame.Origin == frame.Origin
            ? (scene, vehicles)
            : throw new InvalidRequestException(
                nameof(SarRequest.Area), "a scene whose frame has its origin at the anchor of the series, at height 0, is expected.");

        // The area for vehicles up to a height above their ground, or up to a top above mean sea level.
        async Task<(GeoBounds Area, double HighestTop)> ShrinkAsync(double above, double top)
        {
            // From the point below the radar to where a top at its height still appears at the far edge.
            double lowest = double.NegativeInfinity;
            double highest = double.PositiveInfinity;
            GeoBounds bounds = placement.Loaded(
                series.Geometry.ReferenceHeightMetres, series.Geometry.Radar.Position.HeightMetres + 1, reflection, border);
            for (int round = 0; round < MostRounds; round++)
            {
                HeightExtent extent = await source.GetHeightExtentAsync(Request(bounds), ct).ConfigureAwait(false);
                if (!(double.IsFinite(extent.LowestGroundMetres) && double.IsFinite(extent.HighestTopMetres)
                    && extent.LowestGroundMetres <= extent.HighestGroundMetres && extent.HighestGroundMetres <= extent.HighestTopMetres))
                {
                    throw new InvalidRequestException(
                        nameof(SarRequest.Area), "height bounds in order are expected from the scene source.");
                }

                // Bounds of a larger area hold for a smaller one as well, so they only become closer.
                lowest = Math.Max(lowest, extent.LowestGroundMetres);
                highest = Math.Min(highest, Math.Max(top, Math.Max(extent.HighestTopMetres, extent.HighestGroundMetres + above)));
                double before = Size(bounds);
                bounds = placement.Loaded(lowest, highest, reflection, border);
                if (Size(bounds) > WorthAnotherRound * before)
                {
                    break;
                }
            }

            return (bounds, highest);
        }

        // Across the 180 degree meridian the west has the greater longitude.
        static double Size(GeoBounds bounds)
        {
            double width = bounds.EastDegrees - bounds.WestDegrees;
            return (bounds.NorthDegrees - bounds.SouthDegrees) * (width < 0 ? width + 360 : width);
        }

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
