using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Scenes;

/// <summary>Scenes from a map, elevation sources and, if given, props.</summary>
/// <remarks>Each object is built from the whole object, so that neighbouring areas agree.</remarks>
public sealed class GeoSceneSource : ISceneSource
{
    // Water is looked for this far around the area and around each body that was found.
    private const double WaterReachMetres = 1100;
    private const double ConversionErrorMetres = 0.001;
    private const double GroundReachMetres = 1100;
    private const int BridgeRounds = 32;
    private const double RoadReachMetres = 60;

    private const MapLayers LayersForAreas =
        MapLayers.LandCover | MapLayers.Parking | MapLayers.WindPower;

    private readonly IMapSource _map;
    private readonly ImmutableArray<IElevationSource> _sources;
    private readonly SurfaceModelPolicy _policy;
    private readonly IPropSource? _props;
    private readonly TerrainBuilder _terrain;

    /// <summary>
    /// Creates a scene source; the elevation sources are tried in their order. With a cache folder the
    /// levels of standing water found from elevation tiles are kept there for later runs.
    /// </summary>
    public GeoSceneSource(
        IMapSource map, IEnumerable<IElevationSource> sources,
        SurfaceModelPolicy defaultPolicy = SurfaceModelPolicy.EstimateGround, IPropSource? props = null,
        string? cacheFolder = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(sources);
        _map = map;
        _sources = [.. sources];
        _policy = defaultPolicy;
        _props = props;
        _terrain = new TerrainBuilder(_sources, defaultPolicy, map) { LevelFolder = cacheFolder };
    }

    /// <summary>Threads for one terrain; -1 is as many as there are processors. The result is the same.</summary>
    internal int Threads
    {
        init => _terrain.Threads = value;
    }

    /// <summary>
    /// The most bytes of water shapes and water levels kept from one request to the next; 64 MB. They are
    /// used again only for the same water and elevation source.
    /// </summary>
    public long MaxCachedWaterBytes
    {
        get => _terrain.MaxCachedWaterBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _terrain.MaxCachedWaterBytes = value;
        }
    }

    /// <inheritdoc/>
    public async ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var laps = new Laps(Trace, "scene");
        MapData water = await WaterAsync(request.LoadedArea, ct).ConfigureAwait(false);
        laps.Done("water from the map");
        Trace?.Invoke(FormattableString.Invariant($"  water parts read: {water.Water.Length}"));
        TerrainBuildResult built = await _terrain.BuildAsync(request, water.Water, ct).ConfigureAwait(false);
        TerrainResult terrain = built.Terrain;
        return terrain with
        {
            Credits = new CreditSet([.. terrain.Credits, .. water.Credits]),
            Notices = [.. terrain.Notices.Concat(water.Notices).Distinct()],
        };
    }

    // For a measuring run: stage times and the supports of the bridges.
    internal Action<string>? Trace
    {
        get => _terrain.Trace;
        set => _terrain.Trace = value;
    }

    /// <inheritdoc/>
    public async ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var laps = new Laps(Trace, "scene");
        bool asAreas = AsAreas(request);
        MapLayers layers = asAreas ? LayersForAreas : MapLayers.All & ~MapLayers.Water;

        // A surface model used as it is holds the buildings. Whether it is used shows only once the terrain is built,
        // so that comes first here; the buildings of a wide area are by far the largest part of the map.
        MapData? water = null;
        TerrainBuildResult? built = null;
        if (!asAreas && (request.SurfacePolicy ?? _policy) == SurfaceModelPolicy.UseWithoutObjects
            && _sources.Any(source => source.Descriptor.Kind == ElevationKind.Surface))
        {
            water = await WaterAsync(request.LoadedArea, ct).ConfigureAwait(false);
            built = await _terrain.BuildAsync(request, water.Water, ct).ConfigureAwait(false);
            if (built.Terrain.Terrain is SurfaceGrid)
            {
                layers &= ~MapLayers.Buildings;
            }

            laps.Done("terrain before the objects");
        }

        (MapData map, GeoBounds reach, bool cut) = await ObjectsAsync(request.LoadedArea, layers, ct).ConfigureAwait(false);
        laps.Done("map objects");
        Trace?.Invoke(FormattableString.Invariant(
            $"  loaded area {Text(request.LoadedArea)}, objects reach {Text(reach)}"));
        if (water is null || reach != request.LoadedArea)
        {
            water = await WaterAsync(reach, ct).ConfigureAwait(false);
        }

        laps.Done("map water");
        // A way just outside the area still covers ground inside it with its width.
        GeoBounds roads = Grow(request.LoadedArea, RoadReachMetres);
        MapData nearRoads = asAreas
            ? new MapData()
            : await _map.GetFeaturesAsync(roads, MapLayers.Roads, ct).ConfigureAwait(false);
        laps.Done("map roads");
        built ??= await _terrain.BuildAsync(request, water.Water, ct).ConfigureAwait(false);
        TerrainGrid terrain = built.Terrain.Terrain;

        laps.Done("terrain");
        // Objects that reach beyond the loaded area stand on the same corners, asked for a wider area.
        TerrainGrid wide = terrain;
        if (reach != request.LoadedArea)
        {
            var wider = new SceneRequest
            {
                Frame = request.Frame,
                RequestedArea = request.RequestedArea,
                LoadedArea = reach,
                SmallestDetailMetres = request.SmallestDetailMetres,
                Time = request.Time,
                SurfacePolicy = request.SurfacePolicy,
                Objects = request.Objects,
                RequiredElevationSource = built.Terrain.Origin.SourceId,
                RequiredTerrain = request.RequiredTerrain,
            };
            wide = (await _terrain.BuildAsync(wider, water.Water, ct).ConfigureAwait(false)).Terrain.Terrain;
        }

        laps.Done("wider terrain");
        double? Ground(PlanePoint point) => Sample(wide, point);

        // Verticals lean away from the frame's up axis, so a place is taken at the height of its ground.
        PlanePoint Plane(GeoPoint point)
        {
            LocalPoint local = request.Frame.ToLocal(
                new GeoPosition(point.LatitudeDegrees, point.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
            if (Ground(new PlanePoint((float)local.EastMetres, (float)local.NorthMetres)) is double up)
            {
                double height = request.Frame.ToGeographic(local with { UpMetres = up }).HeightMetres;
                local = request.Frame.ToLocal(
                    new GeoPosition(point.LatitudeDegrees, point.LongitudeDegrees, height, VerticalReference.MeanSeaLevel));
            }

            return new PlanePoint((float)local.EastMetres, (float)local.NorthMetres);
        }

        var counts = new NoticeCounts();
        var parts = new SceneParts { Frame = request.Frame, Terrain = terrain };
        string mapId = _map.Descriptor.Id;
        bool surfaceModel = terrain is SurfaceGrid;
        if (!surfaceModel && !asAreas)
        {
            foreach (MapBuilding building in map.Buildings.Where(b => Touches(request.LoadedArea, b.Area.Outer))
                .OrderBy(b => b.Id.Value, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                AddBuilding(parts.Solids, building, Plane, Ground, mapId, counts);
            }
        }

        laps.Done("buildings");
        // Rivers and canals that are mapped as a line only lift a bridge too; brooks and ditches do not.
        var bridgeData = new MapData
        {
            Ways = [.. map.Ways, .. water.Ways.Where(w => w.Kind == MapWayKind.Waterway && w.Class is "river" or "canal")],
            BridgeOutlines = map.BridgeOutlines,
            Water = water.Water,
        };
        TerrainLayout layout = terrain.Layout;
        foreach (BridgeDeck deck in BridgeRule.Build(bridgeData, Plane, Ground, mapId, counts, Trace))
        {
            if (Overlaps(layout, deck))
            {
                parts.Bridges.Add(deck);
            }
        }

        laps.Done("bridges");
        var surfaceData = new MapData
        {
            Areas = [.. map.Areas.Where(a => Touches(request.LoadedArea, a.Area.Outer))],
            Ways = [.. nearRoads.Ways.Where(w => Touches(roads, w.Line))],
            Water = [.. water.Water.Where(w => Touches(request.LoadedArea, w.Outline))],
        };
        foreach (SurfacePatch patch in SurfaceRule.Build(surfaceData, Plane, counts, asAreas, surfaceModel))
        {
            if (Footprint.CrossesItself(patch.Outline) || patch.Holes.Any(h => Footprint.CrossesItself(h)))
            {
                counts.Add("surface.self-crossing", "Left out: {0} areas whose outline crosses itself", "Left out: {0} area whose outline crosses itself", example: patch.Id?.Value);
                continue;
            }

            parts.Surfaces.Add(patch);
        }

        laps.Done("surfaces");
        CreditSet credits = new([.. built.Terrain.Credits, .. map.Credits, .. water.Credits]);
        var notices = new List<Notice>(built.Terrain.Notices);
        notices.AddRange(map.Notices);
        notices.AddRange(water.Notices);
        if ((map.Coastlines.Length > 0 || water.Coastlines.Length > 0)
            && !water.Water.Any(w => w.Kind == WaterKind.Sea) && !map.Water.Any(w => w.Kind == WaterKind.Sea))
        {
            counts.Add("water.sea-missing", "The sea is taken as land here ({0} coastlines)", "The sea is taken as land here ({0} coastline)");
        }

        if (MapCoverage.Describe(request.LoadedArea, request.RequestedArea.Contains, [map, nearRoads, water]) is { } noData)
        {
            notices.Add(noData);
        }

        AddWind(parts.Props, map.Points.Where(p => request.LoadedArea.Contains(p.Position)), Plane, Ground, request.Frame, counts);
        ImmutableArray<SeedUse> seeds = [];
        if (asAreas)
        {
            notices.Add(new Notice("scene.objects-as-areas", surfaceModel
                ? "Towns show as areas; roads, railways, bridges, trees and cars are not shown."
                : FormattableString.Invariant(
                    $"Towns show as areas with an assumed height of {SurfaceRule.BuiltUpHeightMetres} m; roads, railways, bridges, trees, cars and buildings outside towns are not shown.")));
        }
        else if (_props is not null)
        {
            SourceResult<Prop> props = await _props.GetPropsAsync(request.LoadedArea, ct).ConfigureAwait(false);
            seeds = [.. _props.Seeds];
            credits = new([.. credits, .. props.Credits]);
            notices.AddRange(props.Notices);
            foreach (Prop prop in props.Items)
            {
                Stand(parts.Props, prop, Plane, Ground, request.Frame, counts);
            }
        }

        laps.Done("wind and props");
        parts.Credits = credits;
        if (surfaceModel)
        {
            notices.Add(new Notice("scene.surface-model", "Buildings already contained in the height data are not added a second time."));
        }

        if (cut)
        {
            notices.Add(new Notice("scene.bridges-incomplete", "Long bridges may be cut short."));
        }

        notices.AddRange(counts.ToNotices());
        parts.Report = new SceneReport
        {
            Terrain = built.Terrain.Origin,
            BuildingHeights = new HeightShares(
                parts.Solids.Count(s => s.TopUpMetres.Origin == ValueOrigin.Tagged),
                parts.Solids.Count(s => s.TopUpMetres.Origin == ValueOrigin.Surveyed),
                parts.Solids.Count(s => s.TopUpMetres.Origin == ValueOrigin.DerivedFromLevels),
                parts.Solids.Count(s => s.TopUpMetres.Origin == ValueOrigin.Estimated)),
            FilledMarginShare = built.FilledMarginShare,
            Seeds = seeds,
            Notices = [.. notices.Distinct()],
        };
        return Scene.Create(parts);
    }

    /// <inheritdoc/>
    public async ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        bool asAreas = AsAreas(request);
        var laps = new Laps(Trace, "extent");
        GeoBounds around = Grow(request.LoadedArea, GroundReachMetres);
        ImmutableArray<WaterBody> water = [];
        MapData? map = null;
        AreaSummary? summary = null;
        GeoBounds reach;
        if (_map is ISummarisedMapSource summarised)
        {
            summary = await summarised.GetSummaryAsync(around, ct).ConfigureAwait(false);
            reach = summary.BridgeLayers > 0 ? Grow(around, RoadReachMetres) : around;
            laps.Done("map summary");
        }
        else
        {
            water = (await WaterAsync(request.LoadedArea, ct).ConfigureAwait(false)).Water;
            laps.Done("map water");
            (map, reach, _) = await ObjectsAsync(
                around, asAreas ? LayersForAreas : MapLayers.All & ~MapLayers.Water, ct).ConfigureAwait(false);
            laps.Done("map objects");
        }

        double lowest = double.PositiveInfinity, highest = double.NegativeInfinity;
        foreach (IElevationSource source in _sources)
        {
            ElevationDescriptor descriptor = source.Descriptor;
            string id = descriptor.Source.Id;
            if ((request.RequiredElevationSource is { } required && required != id)
                || (request.RequiredTerrain is { } fixedTo && fixedTo.SourceId != id)
                || (descriptor.Kind == ElevationKind.Surface
                    && (request.SurfacePolicy ?? _policy) == SurfaceModelPolicy.Refuse))
            {
                continue;
            }

            // Estimated ground is never above the surface, but takes low heights from farther away, and deep in a wood
            // it lies below the surface by up to a fixed height.
            double below = descriptor.Kind == ElevationKind.Surface
                && (request.SurfacePolicy ?? _policy) == SurfaceModelPolicy.EstimateGround
                    ? 1.1 * GroundEstimator.ReachCells * descriptor.NativeSpacingMetres
                    : 0;
            double sourceLowest = double.PositiveInfinity;

            // The area, and the ground beyond it that a level or a deck there depends on. A block that lies
            // wholly in the area is covered already.
            IEnumerable<GeoBounds> beyond = (summary?.GroundBlocks ?? []).Where(block =>
                block.SouthDegrees < reach.SouthDegrees || block.NorthDegrees > reach.NorthDegrees
                || block.WestDegrees < reach.WestDegrees || block.EastDegrees > reach.EastDegrees);
            bool answered = false;
            foreach (GeoBounds part in beyond.Prepend(reach))
            {
                try
                {
                    if (source is IElevationExtentSource knows)
                    {
                        if (await knows.GetExtentAsync(part, ct).ConfigureAwait(false) is { } extent)
                        {
                            sourceLowest = Math.Min(sourceLowest, extent.LowestMetres);
                            highest = Math.Max(highest, extent.HighestMetres);
                        }

                        if (below > 0
                            && await knows.GetExtentAsync(Grow(part, below), ct).ConfigureAwait(false) is { } wide)
                        {
                            sourceLowest = Math.Min(sourceLowest, wide.LowestMetres);
                        }
                    }
                    else
                    {
                        double spacing = Math.Max(request.SmallestDetailMetres, descriptor.NativeSpacingMetres);
                        ElevationGrid grid = await source.GetElevationAsync(
                            below > 0 ? Grow(part, below) : part, spacing, ct).ConfigureAwait(false);
                        foreach (float height in grid.Heights.Span)
                        {
                            // Comparisons with NaN, a cell without data, are false.
                            sourceLowest = height < sourceLowest ? height : sourceLowest;
                            highest = height > highest ? height : highest;
                        }
                    }

                    answered = true;
                }
                catch (DataUnavailableException)
                {
                    // This source cannot answer here; the other parts and a later source may.
                }
            }

            if (!answered)
            {
                continue;
            }

            lowest = Math.Min(lowest, sourceLowest - (below > 0 ? GroundEstimator.MostCoverMetres : 0));
            laps.Done("elevation");
            foreach (double level in await _terrain
                .WaterLevelsAsync(source, water, request.LoadedArea, ct).ConfigureAwait(false))
            {
                lowest = Math.Min(lowest, level);
                highest = Math.Max(highest, level);
            }

            laps.Done("water levels");
        }

        if (lowest > highest)
        {
            throw new DataUnavailableException("elevation", "no source has a height in the area.", false);
        }

        // The terrain's conversion through nodes may be off by half a millimetre; the bounds are never too narrow.
        lowest -= ConversionErrorMetres;
        highest += ConversionErrorMetres;
        if (summary?.Sea == true)
        {
            lowest = Math.Min(lowest, 0);
            highest = Math.Max(highest, 0);
        }

        double top = highest + (summary is null
            ? HighestObject(map!, request.Frame)
            : Math.Max(summary.ObjectHeightMetres, DeckRise(
                summary.BridgeLayers, summary.PhysicalHeightMetres, summary.MappedDeckHeightMetres)));
        if (asAreas)
        {
            top = Math.Max(top, highest + SurfaceRule.BuiltUpHeightMetres);
        }
        else if (_props is IPropExtentSource stated)
        {
            PropExtent props = await stated.GetExtentAsync(request.LoadedArea, ct).ConfigureAwait(false);
            top = Math.Max(top, Math.Max(highest + props.GreatestHeightMetres, props.GreatestTopMetres ?? top));
        }
        else if (_props is not null)
        {
            SourceResult<Prop> props = await _props.GetPropsAsync(request.LoadedArea, ct).ConfigureAwait(false);
            foreach (Prop prop in props.Items)
            {
                top = Math.Max(top, (prop.BaseHeightMetres ?? highest) + prop.HeightMetres);
            }
        }

        laps.Done("objects");
        return new HeightExtent(lowest, highest, top);
    }

    // The greatest height above the highest ground that any object of the map can reach.
    private static double HighestObject(MapData map, LocalFrame frame)
    {
        // A building is at least as high as the tallest rule of height/1 gives for any type.
        var ignored = new NoticeCounts();
        double highest = 0;
        foreach (MapBuilding building in map.Buildings.SelectMany(b => b.Parts.IsEmpty ? [b] : b.Parts.AsEnumerable()))
        {
            ImmutableArray<PlanePoint> outline =
            [
                .. building.Area.Outer.Select(p =>
                {
                    LocalPoint local = frame.ToLocal(
                        new GeoPosition(p.LatitudeDegrees, p.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
                    return new PlanePoint((float)local.EastMetres, (float)local.NorthMetres);
                }),
            ];
            if (outline.Length >= 3 && !HeightRule.Underground(building))
            {
                HeightResult result = HeightRule.Apply(building, building.Type, outline, 0, "extent", ignored);
                highest = Math.Max(highest, result.TopUpMetres.Value);
            }
        }

        foreach (MapPoint point in map.Points)
        {
            highest = Math.Max(highest, WindSize(point).Height);
        }

        return Math.Max(highest, DeckRise(
            map.Ways.Where(w => w.Bridge).Select(w => w.Layer).Distinct().Count(),
            map.Ways.Max(w => w.MaxPhysicalHeightMetres) ?? 0,
            map.BridgeOutlines.Max(o => o.HeightMetres) ?? 0));
    }

    // Each layer of bridges stands at most a clearance and a deck above what it crosses.
    private static double DeckRise(int layers, double physical, double mapped) =>
        layers > 0 ? ((layers + 1) * (Math.Max(6, physical) + 1)) + mapped : 0;

    private static bool AsAreas(SceneRequest request) => request.Objects switch
    {
        SceneObjects.Single => false,
        SceneObjects.AsAreas => true,
        _ => throw new InvalidRequestException(nameof(request.Objects), "single objects or areas are expected."),
    };

    // Every body that reaches the area or 1 km around it, whole, and every body beside those.
    private async ValueTask<MapData> WaterAsync(GeoBounds area, CancellationToken ct)
    {
        GeoBounds near = Grow(area, WaterReachMetres);
        MapData first = await _map.GetFeaturesAsync(near, MapLayers.Water, ct).ConfigureAwait(false);
        if (first.Water.IsEmpty)
        {
            return first;
        }

        var corners = new List<GeoPoint>
        {
            new(near.SouthDegrees, near.WestDegrees),
            new(near.NorthDegrees, near.EastDegrees),
        };
        // The sea comes in fixed pieces; it has no whole shape to be asked for.
        corners.AddRange(first.Water.Where(body => body.Kind != WaterKind.Sea).SelectMany(body => body.Outline));
        return await _map
            .GetFeaturesAsync(Grow(GeoBounds.From(corners), WaterReachMetres), MapLayers.Water, ct).ConfigureAwait(false);
    }

    // A bridge crosses what lies under it along its whole length, also outside the area.
    private static string Text(GeoBounds area) => FormattableString.Invariant(
        $"{area.SouthDegrees:F4} {area.WestDegrees:F4} to {area.NorthDegrees:F4} {area.EastDegrees:F4}");

    private async ValueTask<(MapData Map, GeoBounds Reach, bool Cut)> ObjectsAsync(
        GeoBounds area, MapLayers layers, CancellationToken ct)
    {
        GeoBounds asked = area;
        for (int round = 0; ; round++)
        {
            MapData map = await _map.GetFeaturesAsync(asked, layers, ct).ConfigureAwait(false);
            var corners = new List<GeoPoint>
            {
                new(asked.SouthDegrees, asked.WestDegrees),
                new(asked.NorthDegrees, asked.EastDegrees),
            };
            corners.AddRange(Needed(map, area));
            corners.AddRange(map.Buildings.Where(b => Touches(area, b.Area.Outer)).SelectMany(b => b.Area.Outer));
            GeoBounds wanted = GeoBounds.From(corners);
            bool grows = wanted.SouthDegrees < asked.SouthDegrees - 1e-9 || wanted.NorthDegrees > asked.NorthDegrees + 1e-9
                || wanted.WestDegrees < asked.WestDegrees - 1e-9 || wanted.EastDegrees > asked.EastDegrees + 1e-9;
            if (!grows || round >= BridgeRounds)
            {
                // The ground beside a deck counts too, as far as the deck is wide.
                return (map, Needed(map, area).Any() ? Grow(asked, RoadReachMetres) : asked, grows);
            }

            asked = wanted;
        }
    }

    // Every place that a deck at the area depends on: the bridge ways that continue it, the outline
    // it lies in with all bridges there, and every lower bridge it crosses, and so on from each.
    private static IEnumerable<GeoPoint> Needed(MapData map, GeoBounds area)
    {
        MapWay[] bridges = [.. map.Ways.Where(w => w.Bridge && !w.Tunnel)];
        List<MapWay> found = [.. bridges.Where(w => Touches(area, w.Line))];
        var taken = new HashSet<MapWay>(found);
        var through = bridges.SelectMany(w => w.Line.Select(at => (At: at, Way: w)))
            .ToLookup(e => e.At, e => e.Way);
        var outlines = new HashSet<MapBridgeOutline>();

        void Take(MapWay way)
        {
            if (taken.Add(way))
            {
                found.Add(way);
            }
        }

        void Open(MapBridgeOutline outline)
        {
            if (outlines.Add(outline))
            {
                foreach (MapWay way in bridges.Where(w => Within(outline.Area.Outer, w.Line)))
                {
                    Take(way);
                }
            }
        }

        foreach (MapBridgeOutline outline in map.BridgeOutlines.Where(o => Touches(area, o.Area.Outer)))
        {
            Open(outline);
        }

        for (int i = 0; i < found.Count; i++)
        {
            MapWay way = found[i];
            // Those it is joined with and the decks it ends on.
            foreach (MapWay next in through[way.Line[0]].Concat(through[way.Line[^1]]))
            {
                Take(next);
            }

            foreach (MapWay lower in bridges.Where(w => w.Layer < way.Layer && Cross(way.Line, w.Line)))
            {
                Take(lower);
            }

            foreach (MapBridgeOutline outline in map.BridgeOutlines.Where(o => Within(o.Area.Outer, way.Line)))
            {
                Open(outline);
            }
        }

        return found.SelectMany(w => w.Line).Concat(outlines.SelectMany(o => o.Area.Outer));
    }

    // Whether a line has a point inside a ring or crosses its edge.
    private static bool Within(ImmutableArray<GeoPoint> ring, ImmutableArray<GeoPoint> line)
    {
        bool Inside(GeoPoint p)
        {
            bool inside = false;
            for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
            {
                GeoPoint a = ring[i], b = ring[j];
                if ((a.LatitudeDegrees > p.LatitudeDegrees) != (b.LatitudeDegrees > p.LatitudeDegrees)
                    && p.LongitudeDegrees < ((b.LongitudeDegrees - a.LongitudeDegrees)
                        * (p.LatitudeDegrees - a.LatitudeDegrees) / (b.LatitudeDegrees - a.LatitudeDegrees))
                        + a.LongitudeDegrees)
                {
                    inside = !inside;
                }
            }

            return inside;
        }

        return line.Any(Inside) || (ring.Length > 0 && Cross(line, ring.Add(ring[0])));
    }

    private static bool Cross(ImmutableArray<GeoPoint> first, ImmutableArray<GeoPoint> second)
    {
        static double Side(GeoPoint a, GeoPoint b, GeoPoint c) =>
            ((b.LongitudeDegrees - a.LongitudeDegrees) * (c.LatitudeDegrees - a.LatitudeDegrees))
            - ((b.LatitudeDegrees - a.LatitudeDegrees) * (c.LongitudeDegrees - a.LongitudeDegrees));

        static bool Apart(GeoPoint a, GeoPoint b, GeoPoint c, GeoPoint d) =>
            Math.Max(a.LongitudeDegrees, b.LongitudeDegrees) < Math.Min(c.LongitudeDegrees, d.LongitudeDegrees)
            || Math.Max(c.LongitudeDegrees, d.LongitudeDegrees) < Math.Min(a.LongitudeDegrees, b.LongitudeDegrees)
            || Math.Max(a.LatitudeDegrees, b.LatitudeDegrees) < Math.Min(c.LatitudeDegrees, d.LatitudeDegrees)
            || Math.Max(c.LatitudeDegrees, d.LatitudeDegrees) < Math.Min(a.LatitudeDegrees, b.LatitudeDegrees);

        for (int i = 1; i < first.Length; i++)
        {
            for (int j = 1; j < second.Length; j++)
            {
                if (!Apart(first[i - 1], first[i], second[j - 1], second[j]) && Side(first[i - 1], first[i], second[j - 1]) * Side(first[i - 1], first[i], second[j]) <= 0
                    && Side(second[j - 1], second[j], first[i - 1]) * Side(second[j - 1], second[j], first[i]) <= 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void AddBuilding(
        IList<Solid> solids, MapBuilding building, Func<GeoPoint, PlanePoint> plane,
        Func<PlanePoint, double?> ground, string sourceId, NoticeCounts counts)
    {
        ImmutableArray<PlanePoint> whole = SurfaceRule.Orient([.. building.Area.Outer.Select(plane)], true, counts, building.Id.Value);
        if (whole.IsEmpty)
        {
            return;
        }

        if (Footprint.Lowest(
            whole, [.. building.Area.Holes.Select(h => h.Select(plane).ToImmutableArray())], ground) is not double lowest)
        {
            counts.Add("building.no-ground", "Left out: {0} buildings with no ground height under them", "Left out: {0} building with no ground height under it", example: building.Id.Value);
            return;
        }

        foreach (MapBuilding part in building.Parts.IsEmpty ? [building] : building.Parts.AsEnumerable())
        {
            ImmutableArray<PlanePoint> outline = SurfaceRule.Orient([.. part.Area.Outer.Select(plane)], true, counts, part.Id.Value);
            if (outline.IsEmpty)
            {
                continue;
            }

            ImmutableArray<ImmutableArray<PlanePoint>> holes =
            [
                .. part.Area.Holes.Select(h => SurfaceRule.Orient([.. h.Select(plane)], false, counts, part.Id.Value)).Where(h => !h.IsEmpty),
            ];
            if (Footprint.CrossesItself(outline) || holes.Any(h => Footprint.CrossesItself(h)))
            {
                counts.Add("building.self-crossing", "Left out: {0} buildings whose outline crosses itself", "Left out: {0} building whose outline crosses itself", example: part.Id.Value);
                continue;
            }

            if (HeightRule.Underground(part))
            {
                counts.Add("building.underground", "Left out: {0} buildings below ground", "Left out: {0} building below ground", example: part.Id.Value);
                continue;
            }

            float baseUp = (float)lowest;
            HeightResult height = HeightRule.Apply(part, part.Type, outline, baseUp, sourceId, counts);
            float walls = height.UndersideUpMetres?.Value ?? baseUp;
            float top = height.TopUpMetres.Value;
            if (!(top > walls && top > baseUp))
            {
                counts.Add("building.flat", "Left out: {0} buildings with no height", "Left out: {0} building with no height", example: part.Id.Value);
                continue;
            }

            solids.Add(new Solid
            {
                Id = part.Id,
                Outline = outline,
                Holes = holes,
                BaseUpMetres = baseUp,
                UndersideUpMetres = height.UndersideUpMetres,
                TopUpMetres = height.TopUpMetres,
                Roof = height.Roof,
                RoofHeightMetres = height.RoofHeightMetres with
                {
                    Value = Math.Min(height.RoofHeightMetres.Value, top - walls),
                },
                RoofDirectionDegrees = height.RoofDirectionDegrees,
            });
        }
    }

    internal static (double Width, double Height) WindSize(MapPoint point)
    {
        if (point.Kind == MapPointKind.WindTurbine)
        {
            double rotor = point.RotorDiameterMetres ?? 80;
            return (rotor, point.HeightMetres ?? ((point.HubHeightMetres ?? 100) + (rotor / 2)));
        }

        return point.Kind == MapPointKind.Windmill ? (8, point.HeightMetres ?? 15) : (0, 0);
    }

    private static void AddWind(
        IList<Prop> props, IEnumerable<MapPoint> points, Func<GeoPoint, PlanePoint> plane,
        Func<PlanePoint, double?> ground, LocalFrame frame, NoticeCounts counts)
    {
        foreach (MapPoint point in points.Where(p => p.Kind != MapPointKind.Tree).OrderBy(p => p.Id.Value, StringComparer.Ordinal))
        {
            (double width, double height) = WindSize(point);
            Stand(props, new Prop
            {
                Kind = point.Kind == MapPointKind.WindTurbine ? PropKind.WindTurbine : PropKind.Windmill,
                Position = point.Position,
                LengthMetres = width,
                WidthMetres = width,
                HeightMetres = height,
                SizeOrigin = point.HeightMetres.HasValue ? ValueOrigin.Tagged : ValueOrigin.Estimated,
                OrientationDegrees = 0,
            }, plane, ground, frame, counts, point.Id.Value);
        }
    }

    // A prop without a height above sea level is put on the terrain of the scene.
    private static void Stand(
        IList<Prop> props, Prop prop, Func<GeoPoint, PlanePoint> plane, Func<PlanePoint, double?> ground,
        LocalFrame frame, NoticeCounts counts, string? example = null)
    {
        if (prop.BaseHeightMetres is null)
        {
            PlanePoint at = plane(prop.Position);
            if (ground(at) is not double up)
            {
                counts.Add("prop.no-ground", "Left out: {0} trees, cars or wind turbines with no ground height under them", "Left out: {0} tree, car or wind turbine with no ground height under it", example: example);
                return;
            }

            double height = frame.ToGeographic(new LocalPoint(at.EastMetres, at.NorthMetres, up)).HeightMetres;
            prop = prop with { BaseHeightMetres = height };
        }

        props.Add(prop);
    }

    // The ground between the corners of the grid; null outside it or beside a corner without data.
    private static double? Sample(TerrainGrid grid, PlanePoint point)
    {
        TerrainLayout layout = grid.Layout;
        double x = (point.EastMetres - layout.WestMetres) / layout.SpacingMetres;
        double y = (point.NorthMetres - layout.SouthMetres) / layout.SpacingMetres;
        if (!(x >= 0 && y >= 0 && x <= layout.Columns - 1 && y <= layout.Rows - 1))
        {
            return null;
        }

        int column = Math.Min((int)x, layout.Columns - 2), row = Math.Min((int)y, layout.Rows - 2);
        double fx = x - column, fy = y - row;
        ReadOnlySpan<float> heights = grid.Heights.Span;
        int at = (row * layout.Columns) + column;
        double south = heights[at] + ((heights[at + 1] - heights[at]) * fx);
        double north = heights[at + layout.Columns] + ((heights[at + layout.Columns + 1] - heights[at + layout.Columns]) * fx);
        double value = south + ((north - south) * fy);
        return double.IsFinite(value) ? value : null;
    }

    private static bool Overlaps(TerrainLayout layout, BridgeDeck deck)
    {
        double west = double.MaxValue, south = double.MaxValue, east = double.MinValue, north = double.MinValue;
        foreach (PlanePoint point in deck.Sections.Value.SelectMany(s => new[] { s.Left, s.Right }))
        {
            west = Math.Min(west, point.EastMetres);
            east = Math.Max(east, point.EastMetres);
            south = Math.Min(south, point.NorthMetres);
            north = Math.Max(north, point.NorthMetres);
        }

        return east >= layout.WestMetres && north >= layout.SouthMetres
            && west <= layout.WestMetres + ((layout.Columns - 1) * layout.SpacingMetres)
            && south <= layout.SouthMetres + ((layout.Rows - 1) * layout.SpacingMetres);
    }

    private static bool Touches(GeoBounds area, ImmutableArray<GeoPoint> points)
    {
        if (points.IsDefaultOrEmpty)
        {
            return false;
        }

        GeoBounds own = GeoBounds.From(points);
        bool across = area.WestDegrees > area.EastDegrees;
        bool east = across
            ? own.EastDegrees >= area.WestDegrees || own.WestDegrees <= area.EastDegrees
            : own.WestDegrees <= area.EastDegrees && own.EastDegrees >= area.WestDegrees;
        return east && own.SouthDegrees <= area.NorthDegrees && own.NorthDegrees >= area.SouthDegrees;
    }

    private static GeoBounds Grow(GeoBounds bounds, double metres)
    {
        double north = metres / 111_000;
        double widest = Math.Max(Math.Abs(bounds.SouthDegrees), Math.Abs(bounds.NorthDegrees));
        double east = north / Math.Max(Math.Cos(Math.Min(widest, 85) * Math.PI / 180), 0.05);
        return new GeoBounds(
            Math.Max(-90, bounds.SouthDegrees - north), Math.IEEERemainder(bounds.WestDegrees - east, 360),
            Math.Min(90, bounds.NorthDegrees + north), Math.IEEERemainder(bounds.EastDegrees + east, 360));
    }
}
