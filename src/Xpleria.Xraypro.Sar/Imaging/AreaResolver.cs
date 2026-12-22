using System.Collections.Immutable;
using System.Globalization;
using System.Globalization;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>Places the area of a request on the real ground and chooses the terrain source for it.</summary>
internal sealed class AreaResolver(ISceneSource source)
{
    // Start values: the finest ground worth reading, the most cells on a side, and how often to try.
    private const double FinestMetres = 1;
    private const double MostCells = 1000;
    private const int MostRounds = 8;

    // A search in steps above this is reported (start value).
    private const double CoarseMetres = 10;

    // Half a side of the ground that is read around a point.
    private const double AroundPoint = 5;

    /// <summary>Places an area seen from an aircraft.</summary>
    /// <exception cref="InvalidRequestException">The request has no place on the ground.</exception>
    /// <exception cref="DataUnavailableException">No terrain covers the area.</exception>
    public async Task<Resolved<SarArea>> ResolveAsync(SarInputs inputs, PlatformState radar, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(radar);

        // The reference height comes from the ground of one source, and the source must cover the area it leads to.
        TerrainOrigin? origin = null;
        for (int round = 0; round < MostRounds; round++)
        {
            (double height, TerrainOrigin used, ImmutableArray<Notice> found) =
                await GroundAsync(inputs, radar, origin, ct).ConfigureAwait(false);
            Resolved<SarArea> placed = RequestConvention.Default.ToSarArea(inputs, radar, height);
            TerrainResult terrain = await CoverAsync(placed.Value, null, ct).ConfigureAwait(false);
            if (terrain.Origin == used)
            {
                return With(placed.Value, terrain, [.. placed.Notices, .. terrain.Notices, .. found]);
            }

            origin = terrain.Origin;
        }

        throw new InvalidRequestException(
            Field(inputs), "the terrain sources disagree about the ground there, so that each leads to an area of the other.");
    }

    /// <summary>Places a further area of a series.</summary>
    /// <exception cref="InvalidRequestException">The area does not fit the series.</exception>
    /// <exception cref="DataUnavailableException">The terrain of the series does not cover the area.</exception>
    public async Task<Resolved<SarArea>> ResolveAsync(SarInputs inputs, SarSeries series, CancellationToken ct)
    {
        Resolved<SarArea> placed = RequestConvention.Default.ToSarArea(inputs, series);
        TerrainResult terrain = await CoverAsync(placed.Value, series.Scene.Terrain, ct).ConfigureAwait(false);
        var seen = new Notice("sar.series", string.Create(
            CultureInfo.InvariantCulture,
            $"The image is made with the radar where it was at {series.Geometry.Radar.Time.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC, like the others of its series."));
        ImmutableArray<Notice> notices = [.. placed.Notices, .. terrain.Notices, seen];
        return series.Scene.Terrain is null
            ? With(placed.Value, terrain, notices)
            : new Resolved<SarArea>(placed.Value, notices, terrain.Credits);
    }

    private static Resolved<SarArea> With(SarArea area, TerrainResult terrain, ImmutableArray<Notice> notices)
    {
        var version = new DataVersion(terrain.Origin.SourceId, terrain.Origin.DatasetVersion);
        SceneSettings scene = area.Series.Scene;
        return new Resolved<SarArea>(
            area.WithScene(scene with
            {
                Terrain = terrain.Origin,
                DataVersions = scene.DataVersions.Contains(version) ? scene.DataVersions : scene.DataVersions.Add(version),
            }),
            notices, terrain.Credits);
    }

    private static string Field(SarInputs inputs) =>
        inputs.Polygon is not null ? nameof(inputs.Polygon)
        : inputs.CentrePoint is not null ? nameof(inputs.CentrePoint)
        : nameof(inputs.SlantRangeMetres);

    // The terrain of the whole area, only to learn which source covers it.
    private async Task<TerrainResult> CoverAsync(SarArea area, TerrainOrigin? required, CancellationToken ct) =>
        await source.GetTerrainAsync(
            new SceneRequest
            {
                Frame = FrameAt(area.Series.Geometry.Anchor),
                RequestedArea = SceneFootprint.FromQuad(area.Corners),
                LoadedArea = GeoBounds.From(area.Corners.Corners),
                SmallestDetailMetres = Detail(Math.Max(area.LengthMetres, area.WidthMetres)),
                Time = area.Series.Geometry.Radar.Time,
                SurfacePolicy = area.Series.Scene.SurfacePolicy,
                RequiredTerrain = required,
            },
            ct).ConfigureAwait(false);

    private async Task<(double Height, TerrainOrigin Origin, ImmutableArray<Notice> Notices)> GroundAsync(
        SarInputs inputs, PlatformState radar, TerrainOrigin? origin, CancellationToken ct)
    {
        if (inputs.Polygon is not null || inputs.CentrePoint is not null)
        {
            GeoPoint point = inputs.Polygon?.Centre ?? inputs.CentrePoint!.Value;

            // Placing it once at a height below the radar checks the inputs before any data is read.
            _ = RequestConvention.Default.ToSarArea(inputs, radar, Math.Min(0, radar.Position.HeightMetres - 1));
            TerrainResult terrain = await source.GetTerrainAsync(
                Around(point, [point], AroundPoint, FinestMetres, radar.Time, origin), ct).ConfigureAwait(false);
            double height = GroundSearch.HeightAt(terrain, point);
            return double.IsNaN(height)
                ? throw new InvalidRequestException(Field(inputs), "the ground there has no data.")
                : (height, terrain.Origin, []);
        }

        (double azimuth, double range) = Direction(inputs, radar);
        (TerrainResult strip, bool coarse) = await StripAsync(radar, azimuth, range, origin, ct).ConfigureAwait(false);
        GroundSearch.Result found = GroundSearch.Find(strip, radar.Position, azimuth, range);
        var notices = new List<Notice>();
        if (found.Ambiguity is Notice several)
        {
            notices.Add(several);
        }

        if (coarse)
        {
            notices.Add(new Notice("sar.range-coarse", string.Create(
                CultureInfo.InvariantCulture,
                $"The ground was searched in steps of {strip.Terrain.Layout.SpacingMetres:0} m; a narrow valley or peak that is nearer to the radar can have been missed.")));
        }

        return (found.HeightMetres, strip.Origin, [.. notices]);
    }

    // Direction at the radar from true north, and the range, both checked.
    private static (double Azimuth, double Range) Direction(SarInputs inputs, PlatformState radar)
    {
        // Any ground that the range reaches will do: the direction does not depend on it.
        double range = inputs.SlantRangeMetres
            ?? throw new InvalidRequestException(nameof(inputs.SlantRangeMetres), "a value is expected.");
        if (!(range > 0 && double.IsFinite(range)))
        {
            throw new InvalidRequestException(nameof(inputs.SlantRangeMetres), "a range above 0 is expected.");
        }

        double direction = inputs.CentreDirectionDegrees
            ?? throw new InvalidRequestException(nameof(inputs.CentreDirectionDegrees), "a value is expected.");
        if (!double.IsFinite(direction))
        {
            throw new InvalidRequestException(nameof(inputs.CentreDirectionDegrees), "a finite number is expected.");
        }

        return inputs.DirectionReference switch
        {
            DirectionReference.TrueNorth => (direction, range),
            DirectionReference.AircraftNose when radar.HeadingDegrees is double heading => (direction + heading, range),
            DirectionReference.AircraftNose => throw new InvalidRequestException(
                nameof(DirectionReference), "the heading is not known; state the direction from true north."),
            _ => throw new InvalidRequestException(nameof(DirectionReference), "state true north or aircraft nose."),
        };
    }

    // The ground along the direction, wherever the range can be reached. Like the area around an image, the stretch
    // starts as the longest and shrinks with the heights on it, so it never loses a place. A long stretch is read in
    // coarse steps, because the ground is loaded as an area. Data that are coarse themselves are not reported.
    private async Task<(TerrainResult Strip, bool Coarse)> StripAsync(
        PlatformState radar, double azimuth, double range, TerrainOrigin? origin, CancellationToken ct)
    {
        // Heights above the radar cannot be reached by looking down.
        GeoPosition position = radar.Position;
        double lowest = double.NegativeInfinity;
        double highest = position.HeightMetres;
        double from = 0;
        double to = GroundSearch.OnLevel(position, azimuth, range, highest);
        for (int round = 0; round < SceneLoader.MostRounds; round++)
        {
            // Asked at the finest detail: averages over coarser cells would hide peaks and valleys.
            HeightExtent extent = await source.GetHeightExtentAsync(Stretch(FinestMetres), ct).ConfigureAwait(false);
            if (!(double.IsFinite(extent.LowestGroundMetres) && double.IsFinite(extent.HighestGroundMetres)
                && extent.LowestGroundMetres <= extent.HighestGroundMetres))
            {
                throw new InvalidRequestException(
                    nameof(SarInputs.SlantRangeMetres), "height bounds in order are expected from the scene source.");
            }

            lowest = Math.Min(Math.Max(lowest, extent.LowestGroundMetres), position.HeightMetres);
            highest = Math.Min(highest, extent.HighestGroundMetres);
            double before = to - from + (2 * Spare(FinestMetres));
            from = GroundSearch.OnLevel(position, azimuth, range, lowest);
            to = Math.Max(from, GroundSearch.OnLevel(position, azimuth, range, highest));
            if (to - from + (2 * Spare(FinestMetres)) > SceneLoader.WorthAnotherRound * before)
            {
                break;
            }
        }

        double step = Detail(to - from);
        TerrainResult strip = await source.GetTerrainAsync(Stretch(step), ct).ConfigureAwait(false);
        return (strip, step > CoarseMetres && strip.Terrain.Layout.SpacingMetres > CoarseMetres);

        SceneRequest Stretch(double detail)
        {
            (double start, double end) = (Math.Max(0, from - Spare(detail)), to + Spare(detail));
            GeoPoint[] line = [.. Enumerable.Range(0, 9).Select(i =>
                Geodesy.From(position.Point, azimuth, start + ((end - start) * i / 8)).Point)];
            return Around(line[4], line, AroundPoint, detail, radar.Time, origin);
        }

        static double Spare(double detail) => 20 + (4 * detail);
    }

    // Only the middle must have data. Gaps elsewhere are for the search to judge.
    private static SceneRequest Around(
        GeoPoint middle, IReadOnlyList<GeoPoint> points, double margin, double detail, DateTimeOffset time, TerrainOrigin? origin)
    {
        double reach = (margin + (2 * detail)) * Math.Sqrt(2);
        return new SceneRequest
        {
            Frame = FrameAt(middle),
            RequestedArea = SceneFootprint.FromQuad(new GeoQuad(
                Corner(middle, 315, 1), Corner(middle, 45, 1), Corner(middle, 135, 1), Corner(middle, 225, 1))),
            LoadedArea = GeoBounds.From(points.SelectMany(point =>
                new[] { 45.0, 135, 225, 315 }.Select(azimuth => Corner(point, azimuth, reach)))),
            SmallestDetailMetres = detail,
            Time = time,
            RequiredTerrain = origin,
        };

        static GeoPoint Corner(GeoPoint point, double azimuth, double distance) => Geodesy.From(point, azimuth, distance).Point;
    }

    private static double Detail(double longestSide) => Math.Max(FinestMetres, longestSide / MostCells);

    private static LocalFrame FrameAt(GeoPoint point) =>
        new(new GeoPosition(point.LatitudeDegrees, point.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
}
