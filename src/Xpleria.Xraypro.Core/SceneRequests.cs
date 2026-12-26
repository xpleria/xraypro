namespace Xpleria.Xraypro.Core;

/// <summary>A range of latitude and longitude. West greater than east crosses the 180 degree meridian.</summary>
/// <param name="SouthDegrees">Southern edge.</param>
/// <param name="WestDegrees">Western edge.</param>
/// <param name="NorthDegrees">Northern edge.</param>
/// <param name="EastDegrees">Eastern edge.</param>
public readonly record struct GeoBounds(
    double SouthDegrees, double WestDegrees, double NorthDegrees, double EastDegrees)
{
    /// <summary>The smallest bounds around the points, also across the 180 degree meridian.</summary>
    /// <exception cref="InvalidRequestException">There is no point, or one is not usable.</exception>
    public static GeoBounds From(IEnumerable<GeoPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        double south = 90;
        double north = -90;
        var longitudes = new List<double>();
        foreach (GeoPoint point in points)
        {
            point.Check(nameof(points));
            south = Math.Min(south, point.LatitudeDegrees);
            north = Math.Max(north, point.LatitudeDegrees);
            longitudes.Add(Wgs84.NormalizeLongitude(point.LongitudeDegrees));
        }

        if (longitudes.Count == 0)
        {
            throw new InvalidRequestException(nameof(points), "at least one point is expected.");
        }

        // The widest gap between neighbouring longitudes is what the bounds leave out.
        longitudes.Sort();
        double west = longitudes[0];
        double east = longitudes[^1];
        double gap = west + 360 - east;
        for (int i = 1; i < longitudes.Count; i++)
        {
            if (longitudes[i] - longitudes[i - 1] > gap)
            {
                gap = longitudes[i] - longitudes[i - 1];
                (west, east) = (longitudes[i], longitudes[i - 1]);
            }
        }

        return new GeoBounds(south, west, north, east);
    }

    /// <summary>True if the point lies inside, edges included.</summary>
    public bool Contains(GeoPoint point)
    {
        double west = WestDegrees;
        double east = EastDegrees;
        bool Covers(double longitude) => west <= east
            ? longitude >= west && longitude <= east
            : longitude >= west || longitude <= east;

        // The 180 degree meridian has two names; an edge may be given with either.
        double normalized = Wgs84.NormalizeLongitude(point.LongitudeDegrees);
        bool inLongitude = Covers(normalized) || (normalized == -180 && Covers(180));
        return inLongitude && point.LatitudeDegrees >= SouthDegrees && point.LatitudeDegrees <= NorthDegrees;
    }
}

/// <summary>The exact outline of an area a scene is asked for.</summary>
public sealed class SceneFootprint
{
    private readonly Func<GeoPoint, bool> _contains;

    private SceneFootprint(Func<GeoPoint, bool> contains) => _contains = contains;

    /// <summary>The area of a quadrangle.</summary>
    public static SceneFootprint FromQuad(GeoQuad quad)
    {
        ArgumentNullException.ThrowIfNull(quad);
        return new SceneFootprint(quad.Contains);
    }

    /// <summary>The part of a circle on the ground that a sector covers.</summary>
    public static SceneFootprint FromSector(GeoPoint radar, Sector sector, double groundRadiusMetres)
    {
        radar.Check(nameof(radar));
        Require.Finite(sector.CentreAzimuthDegrees, nameof(sector));
        Scan.CheckOpening(sector.AzimuthOpeningDegrees, nameof(sector));
        Require.Positive(groundRadiusMetres, nameof(groundRadiusMetres));
        return new SceneFootprint(point =>
        {
            GroundPath path = Geodesy.Between(radar, point);
            return path.DistanceMetres <= groundRadiusMetres
                && (path.DistanceMetres == 0 || sector.AzimuthOpeningDegrees >= 360
                    || Math.Abs(Angles.Difference(path.StartAzimuthDegrees, sector.CentreAzimuthDegrees))
                        <= sector.AzimuthOpeningDegrees / 2);
        });
    }

    /// <summary>True if the point lies inside the outline.</summary>
    public bool Contains(GeoPoint point) => _contains(point);
}

/// <summary>What a scene source is asked for.</summary>
public sealed class SceneRequest
{
    /// <summary>Frame of the scene and of the terrain grid; the source uses exactly this one.</summary>
    public required LocalFrame Frame { get; init; }

    /// <summary>The area the source must cover.</summary>
    public required SceneFootprint RequestedArea { get; init; }

    /// <summary>The area with its margins.</summary>
    public required GeoBounds LoadedArea { get; init; }

    /// <summary>Objects below this size may be merged.</summary>
    public required double SmallestDetailMetres { get; init; }

    /// <summary>Time of the scene.</summary>
    public required DateTimeOffset Time { get; init; }

    /// <summary>Overrides the source's policy for surface models.</summary>
    public SurfaceModelPolicy? SurfacePolicy { get; init; }

    /// <summary>How buildings, roads and small objects arrive.</summary>
    public SceneObjects Objects { get; init; } = SceneObjects.Single;

    /// <summary>Elevation source chosen by the application.</summary>
    public string? RequiredElevationSource { get; init; }

    /// <summary>Terrain fixed by an earlier answer.</summary>
    public TerrainOrigin? RequiredTerrain { get; init; }
}

/// <summary>
/// Bounds of the heights in the whole loaded area, above mean sea level. They may be too wide, never too narrow.
/// </summary>
/// <param name="LowestGroundMetres">No ground lies lower.</param>
/// <param name="HighestGroundMetres">No ground lies higher.</param>
/// <param name="HighestTopMetres">Neither ground nor any object reaches higher.</param>
public sealed record HeightExtent(double LowestGroundMetres, double HighestGroundMetres, double HighestTopMetres);

/// <summary>Gives terrain and scenes.</summary>
public interface ISceneSource
{
    /// <summary>The terrain alone.</summary>
    ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct);

    /// <summary>The whole scene.</summary>
    ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct);

    /// <summary>
    /// Bounds for everything the other two methods would give for the same request, whichever elevation source answers.
    /// It should be fast and not build the scene.
    /// </summary>
    /// <remarks>
    /// An elevation source that cannot tell its extremes without loading (one without
    /// <c>IElevationExtentSource</c>) is loaded in full for the bounds, and large areas are then refused.
    /// </remarks>
    ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct);
}

/// <summary>
/// One scene built by hand, given for every request. Its coverage is not checked; a request
/// for another terrain or elevation source is refused. It answers in the frame of its scene,
/// whatever frame the request names: the caller must compare the frame of the answer.
/// </summary>
public sealed class FixedSceneSource : ISceneSource
{
    private readonly Scene _scene;
    private readonly Lazy<HeightExtent> _extent;

    /// <summary>Creates the source.</summary>
    public FixedSceneSource(Scene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _scene = scene;
        _extent = new Lazy<HeightExtent>(() => SceneHeights.Of(scene));
    }

    /// <inheritdoc/>
    public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct)
    {
        Check(request, ct);
        return new ValueTask<TerrainResult>(new TerrainResult(
            _scene.Frame, _scene.Terrain, _scene.Report.Terrain, _scene.Credits, _scene.Report.Notices));
    }

    /// <inheritdoc/>
    public ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
    {
        Check(request, ct);
        return new ValueTask<Scene>(_scene);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The bounds are those of the whole scene. They hold for scenes that reach up to 600 km from the origin of their
    /// frame; farther out the highest values can be too low.
    /// </remarks>
    public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct)
    {
        Check(request, ct);
        return new ValueTask<HeightExtent>(_extent.Value);
    }

    private void Check(SceneRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        TerrainOrigin origin = _scene.Report.Terrain;
        if ((request.RequiredTerrain is not null && request.RequiredTerrain != origin)
            || (request.RequiredElevationSource is not null && request.RequiredElevationSource != origin.SourceId))
        {
            throw new DataUnavailableException(origin.SourceId, "the required terrain is not available.", false);
        }
    }
}
