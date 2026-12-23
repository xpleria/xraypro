using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Moving;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>A scene with the heights that its area was chosen for.</summary>
/// <param name="Scene">The scene.</param>
/// <param name="Area">What was loaded.</param>
/// <param name="LowestMetres">No ground in the area lies lower, above mean sea level.</param>
/// <param name="HighestMetres">Nothing in it reaches higher, vehicles included.</param>
/// <param name="Vehicles">The vehicles in the area; null without a source of them.</param>
internal sealed record LoadedScene(
    Scene Scene, GeoBounds Area, double LowestMetres, double HighestMetres, FoundVehicles? Vehicles);

/// <summary>Gets the scene of an image with everything around it that affects a pixel.</summary>
internal static class SceneLoader
{
    /// <summary>How often the heights are asked for at most (start value).</summary>
    public const int MostRounds = 8;

    /// <summary>Another question is worth it only if the area became smaller than this share of it (start value).</summary>
    public const double WorthAnotherRound = 0.9;

    /// <summary>Loads the scene.</summary>
    /// <param name="source">Gives the scene.</param>
    /// <param name="placement">Where the image lies.</param>
    /// <param name="area">The area of the request, with time and series.</param>
    /// <param name="reflection">Greatest distance over which a reflection is followed.</param>
    /// <param name="border">Border that finished pixels need.</param>
    /// <param name="find">Finds the vehicles of an area; null means that there are none.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <exception cref="InvalidRequestException">The bounds of the heights are not in order, or the scene lies elsewhere.</exception>
    /// <exception cref="DataUnavailableException">The scene stands on another terrain than the series.</exception>
    public static async Task<LoadedScene> LoadAsync(
        ISceneSource source, ImagePlacement placement, SarArea area, double reflection, double border,
        Func<GeoBounds, Task<FoundVehicles>>? find, CancellationToken ct)
    {
        SarSeries series = area.Series;
        SceneRequest request = Request(
            series, placement.Grid.PixelSpacingMetres, SceneFootprint.FromQuad(placement.Outline(border)), series.Scene.Terrain);

        // Vehicles are not in the heights of the source. One that reaches higher than expected matters from farther away,
        // and there may be more like it.
        double room = find is null ? 0 : WaitingVehicles.RoomMetres;
        double vehicleTop = double.NegativeInfinity;
        (GeoBounds loaded, double lowest, double highest) = await ShrinkAsync().ConfigureAwait(false);
        FoundVehicles? vehicles = null;
        while (find is not null)
        {
            vehicles = await find(loaded).ConfigureAwait(false);
            (double height, double top) = vehicles.Reach();
            if (height <= room && top <= highest)
            {
                break;
            }

            (room, vehicleTop) = (Math.Max(room, height), Math.Max(vehicleTop, top));
            (loaded, lowest, highest) = await ShrinkAsync().ConfigureAwait(false);
        }

        Scene scene = await SceneAsync(source, request, loaded, ct).ConfigureAwait(false);
        return new LoadedScene(scene, loaded, lowest, highest, vehicles);

        // It starts from the point below the radar and ends where a top at its height still appears at the far edge.
        Task<(GeoBounds Area, double Lowest, double Highest)> ShrinkAsync() => SceneLoader.ShrinkAsync(
            source, request, (low, high) => placement.Loaded(low, high, reflection, border),
            series.Geometry.ReferenceHeightMetres, series.Geometry.Radar.Position.HeightMetres + 1, room, vehicleTop, ct);
    }

    /// <summary>A request for scenes of a series. Its loaded area is empty and must be set.</summary>
    /// <param name="series">The series.</param>
    /// <param name="spacing">Size of a pixel.</param>
    /// <param name="requested">What the source must cover.</param>
    /// <param name="terrain">The terrain that the scene must stand on; null lets the source choose.</param>
    public static SceneRequest Request(SarSeries series, double spacing, SceneFootprint requested, TerrainOrigin? terrain)
    {
        GeoPoint anchor = series.Geometry.Anchor;
        return new SceneRequest
        {
            Frame = new LocalFrame(
                new GeoPosition(anchor.LatitudeDegrees, anchor.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel)),
            RequestedArea = requested,
            LoadedArea = default,
            SmallestDetailMetres = spacing,
            Time = series.Geometry.Radar.Time,
            SurfacePolicy = series.Scene.SurfacePolicy,
            RequiredTerrain = terrain,
        };
    }

    /// <summary>
    /// Chooses the area of a scene. It starts as the widest that can matter and shrinks with the heights in it. So each area
    /// on the way holds everything that affects a pixel, and it does not matter after which round this ends. The other way
    /// round, from the image outwards, a building in front of level ground would never be seen.
    /// </summary>
    /// <param name="source">Gives the heights.</param>
    /// <param name="request">The request, whose loaded area is replaced.</param>
    /// <param name="areaFor">The area for a lowest ground and a highest top.</param>
    /// <param name="low">Lowest ground for the first area.</param>
    /// <param name="high">Highest top for the first area.</param>
    /// <param name="above">Room for vehicles above the ground.</param>
    /// <param name="top">Highest top of a vehicle above mean sea level; negative infinity if none is known.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>The area, and the bounds of the heights in it.</returns>
    /// <exception cref="InvalidRequestException">The bounds of the heights are not in order.</exception>
    public static async Task<(GeoBounds Area, double Lowest, double Highest)> ShrinkAsync(
        ISceneSource source, SceneRequest request, Func<double, double, GeoBounds> areaFor, double low, double high,
        double above, double top, CancellationToken ct)
    {
        double lowest = double.NegativeInfinity;
        double highest = double.PositiveInfinity;
        GeoBounds bounds = areaFor(low, high);
        for (int round = 0; round < MostRounds; round++)
        {
            HeightExtent extent = await HeightsAsync(source, request, bounds, ct).ConfigureAwait(false);

            // Bounds of a larger area hold for a smaller one as well, so they only become closer.
            lowest = Math.Max(lowest, extent.LowestGroundMetres);
            highest = Math.Min(highest, Math.Max(top, Math.Max(extent.HighestTopMetres, extent.HighestGroundMetres + above)));
            double before = Size(bounds);
            bounds = areaFor(lowest, highest);
            if (Size(bounds) > WorthAnotherRound * before)
            {
                break;
            }
        }

        return (bounds, lowest, highest);

        // Across the 180 degree meridian the west has the greater longitude.
        static double Size(GeoBounds bounds)
        {
            double width = bounds.EastDegrees - bounds.WestDegrees;
            return (bounds.NorthDegrees - bounds.SouthDegrees) * (width < 0 ? width + 360 : width);
        }
    }

    /// <summary>Bounds of the heights in an area.</summary>
    /// <exception cref="InvalidRequestException">They are not in order.</exception>
    public static async Task<HeightExtent> HeightsAsync(
        ISceneSource source, SceneRequest request, GeoBounds area, CancellationToken ct)
    {
        HeightExtent extent = await source.GetHeightExtentAsync(With(request, area), ct).ConfigureAwait(false);
        return double.IsFinite(extent.LowestGroundMetres) && double.IsFinite(extent.HighestTopMetres)
            && extent.LowestGroundMetres <= extent.HighestGroundMetres && extent.HighestGroundMetres <= extent.HighestTopMetres
            ? extent
            : throw new InvalidRequestException(
                nameof(SarRequest.Area), "height bounds in order are expected from the scene source.");
    }

    /// <summary>Gets the scene of an area and checks where it lies and on which terrain it stands.</summary>
    /// <exception cref="InvalidRequestException">The scene lies elsewhere.</exception>
    /// <exception cref="DataUnavailableException">It stands on another terrain than the request names.</exception>
    public static async Task<Scene> SceneAsync(
        ISceneSource source, SceneRequest request, GeoBounds area, CancellationToken ct)
    {
        Scene scene = await source.GetSceneAsync(With(request, area), ct).ConfigureAwait(false);
        if (request.RequiredTerrain is TerrainOrigin required && scene.Report.Terrain != required)
        {
            TerrainOrigin given = scene.Report.Terrain;
            throw new DataUnavailableException(
                required.SourceId,
                $"the scene stands on the terrain {given.SourceId} {given.DatasetVersion}, not on that of the series, {required.DatasetVersion}.",
                false);
        }

        return scene.Frame.Origin == request.Frame.Origin
            ? scene
            : throw new InvalidRequestException(
                nameof(SarRequest.Area), "a scene whose frame has its origin at the anchor of the series, at height 0, is expected.");
    }

    private static SceneRequest With(SceneRequest request, GeoBounds area) => new()
    {
        Frame = request.Frame,
        RequestedArea = request.RequestedArea,
        LoadedArea = area,
        SmallestDetailMetres = request.SmallestDetailMetres,
        Time = request.Time,
        SurfacePolicy = request.SurfacePolicy,
        RequiredTerrain = request.RequiredTerrain,
    };
}
