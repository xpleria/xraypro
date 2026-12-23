using System.Collections.Immutable;
using System.Globalization;
using OsmSharp;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Map;

// Converts complete OSM primitives to typed features. No request-area clipping is done here.
internal static class OsmFeatures
{
    internal static MapData Read(
        IReadOnlyDictionary<long, Node> nodes, IReadOnlyDictionary<long, Way> ways,
        IReadOnlyCollection<Relation> relations, GeoBounds? extractBox, NoticeCounts counts, MapLayers layers = MapLayers.All)
    {
        var reader = new Reader(nodes, ways, extractBox, counts, layers);
        return reader.Read(relations);
    }

    /// <summary>
    /// The objects of a tile that <see cref="Read"/> can use for these layers. A tile holds the members and the nodes
    /// of its objects, so each can be looked at by itself.
    /// </summary>
    internal static OsmGeo[] Needed(OsmGeo[] tile, MapLayers layers)
    {
        var ways = new HashSet<long>();
        foreach (OsmGeo item in tile)
        {
            if (item is Relation relation && Reader.Uses(relation, layers))
            {
                ways.UnionWith((relation.Members ?? []).Where(m => m.Type == OsmGeoType.Way).Select(m => m.Id));
            }
        }

        var nodes = new HashSet<long>();
        foreach (OsmGeo item in tile)
        {
            if (item is Way { Id: long id } way && (ways.Contains(id) || Reader.Uses(way, layers)))
            {
                ways.Add(id);
                nodes.UnionWith(way.Nodes ?? []);
            }
        }

        bool points = (layers & Reader.PointLayers) != 0;
        return [.. tile.Where(item => item switch
        {
            Node { Id: long id } node => nodes.Contains(id) || (points && node.Tags is { Count: > 0 }),
            Way { Id: long id } => ways.Contains(id),
            Relation relation => Reader.Uses(relation, layers),
            _ => false,
        })];
    }

    internal static MapLayers LayerOf(MapAreaKind kind) => kind switch
    {
        MapAreaKind.Parking => MapLayers.Parking,
        MapAreaKind.Square => MapLayers.Roads,
        _ => MapLayers.LandCover,
    };

    // Only what the asked layers hold is made; notices are about these features only.
    private sealed class Reader(
        IReadOnlyDictionary<long, Node> nodes, IReadOnlyDictionary<long, Way> ways,
        GeoBounds? box, NoticeCounts counts, MapLayers layers)
    {
        private readonly List<MapBuilding> buildings = [];
        private readonly List<MapBuilding> parts = [];
        private readonly List<MapWay> lines = [];
        private readonly List<MapBridgeOutline> bridges = [];
        private readonly List<MapArea> areas = [];
        private readonly List<WaterBody> water = [];
        private readonly List<MapPoint> points = [];
        private readonly List<(string Id, ImmutableArray<GeoPoint> Line)> coasts = [];
        private readonly HashSet<long> areaMembers = [];

        internal const MapLayers PointLayers = MapLayers.Trees | MapLayers.WindPower;

        private bool Has(MapLayers layer) => (layers & layer) != 0;

        internal static bool Uses(Relation relation, MapLayers layers) =>
            Tag(relation, "type") == "multipolygon" && AsArea(relation, layers);

        internal static bool Uses(Way way, MapLayers layers) => (ShownAsLine(way) & layers) != 0 || AsArea(way, layers);

        // The layers an area feature can show in; one that shows in none is read with the land cover.
        private static MapLayers Shown(OsmGeo o)
        {
            MapLayers shown = (IsBuilding(o) || IsPart(o) ? MapLayers.Buildings : MapLayers.None)
                | (WaterType(o) is not null ? MapLayers.Water : MapLayers.None)
                | (Tag(o, "man_made") == "bridge" ? MapLayers.Bridges : MapLayers.None)
                | (AreaClass(o) is (MapAreaKind kind, _) ? LayerOf(kind) : MapLayers.None);
            return shown == MapLayers.None ? MapLayers.LandCover : shown;
        }

        // The layers a way can show in as a line; to be kept in step with AddWay.
        private static MapLayers ShownAsLine(Way way)
        {
            MapLayers shown = Tag(way, "natural") == "coastline" ? MapLayers.Water : MapLayers.None;
            MapLayers line = Tag(way, "highway") is not null && Tag(way, "area") != "yes" ? MapLayers.Roads
                : Tag(way, "railway") is "rail" or "light_rail" or "narrow_gauge" or "tram" ? MapLayers.Roads
                : Tag(way, "waterway") is "stream" or "river" or "canal" or "ditch" ? MapLayers.Water
                : MapLayers.None;
            return line == MapLayers.None ? shown
                : shown | line | (Yes(Tag(way, "bridge")) ? MapLayers.Bridges : MapLayers.None);
        }

        private static bool AsArea(OsmGeo o, MapLayers layers) => IsAreaFeature(o) && (Shown(o) & layers) != 0;

        internal MapData Read(IReadOnlyCollection<Relation> relations)
        {
            foreach (Relation relation in relations.OrderBy(r => r.Id))
            {
                if (relation.Id is not long id || !Uses(relation, layers)) continue;
                string key = Id("relation", id).Value;
                bool isWater = WaterType(relation) is not null;
                List<MapPolygon> polygons = RelationPolygons(relation, key, isWater);
                foreach (MapPolygon polygon in polygons) AddArea(relation, key, polygon);
                // An outer way that says what the relation says is not a second feature.
                if (polygons.Count > 0) foreach (RelationMember member in relation.Members ?? [])
                    if (member.Type == OsmGeoType.Way && (member.Role == "outer" || string.IsNullOrEmpty(member.Role))
                        && ways.TryGetValue(member.Id, out Way? outline) && Meaning(outline) == Meaning(relation))
                        areaMembers.Add(member.Id);
            }

            foreach (var pair in ways.Where(p => Uses(p.Value, layers)).OrderBy(p => p.Key))
            {
                Way way = pair.Value;
                string key = Id("way", pair.Key).Value;
                if (Has(MapLayers.Water) && Tag(way, "natural") == "coastline" && TryLine(way.Nodes, out var coast)) coasts.Add((key, coast));
                if (Has(ShownAsLine(way))) AddWay(way, key);
                if (!areaMembers.Contains(pair.Key) && AsArea(way, layers))
                {
                    List<GeoPoint> ring = Coordinates(way.Nodes, key);
                    if (FinishRing(ring, key, WaterType(way) is not null, Tag(way, "name")))
                        AddArea(way, key, new MapPolygon { Outer = [.. ring] });
                }
            }

            if (Has(PointLayers))
                foreach (var pair in nodes.Where(p => p.Value.Tags is { Count: > 0 }).OrderBy(p => p.Key)) AddPoint(pair.Value, Id("node", pair.Key).Value);
            var assigned = new HashSet<MapBuilding>();
            var index = new PartIndex(parts);
            var outputBuildings = new List<MapBuilding>();
            foreach (MapBuilding building in buildings.OrderBy(b => b.Id.Value, StringComparer.Ordinal))
            {
                var children = index.Near(building.Area)
                    .Where(p => !assigned.Contains(p) && ContainsPolygon(building.Area, p.Area))
                    .OrderBy(p => p.Id.Value, StringComparer.Ordinal).ToArray();
                foreach (MapBuilding child in children) assigned.Add(child);
                MapBuilding[] shaped = [.. children.Select(p => p.Type == "yes" ? CopyBuilding(p, building.Type, []) : p)];
                // Parts that leave much of the outline bare do not stand for the building: the outline is drawn too.
                if (shaped.Length > 0 && PartCover.Share(building.Area, shaped) < PartCover.Whole)
                {
                    shaped = [PartCover.Copy(building, PartCover.HeightMeansAPart(building, shaped) ? null : building.HeightMetres), .. shaped];
                }
                outputBuildings.Add(CopyBuilding(building, building.Type, [.. shaped]));
            }
            outputBuildings.AddRange(parts.Where(p => !assigned.Contains(p)));
            return new MapData
            {
                Buildings = [.. outputBuildings.OrderBy(b => b.Id.Value, StringComparer.Ordinal)],
                Ways = [.. lines.OrderBy(w => w.Id.Value, StringComparer.Ordinal)],
                BridgeOutlines = [.. bridges.OrderBy(b => b.Id.Value, StringComparer.Ordinal)],
                Areas = [.. areas.OrderBy(a => a.Id.Value, StringComparer.Ordinal)],
                Water = [.. water.OrderBy(w => w.Id.Value, StringComparer.Ordinal)],
                Points = [.. points.OrderBy(p => p.Id.Value, StringComparer.Ordinal)],
                Coastlines = [.. coasts.OrderBy(c => c.Id, StringComparer.Ordinal).Select(c => c.Line)],
            };
        }

        private static FeatureId Id(string kind, long id) => new(FormattableString.Invariant($"osm:{kind}/{id}"));
        private static string? Tag(OsmGeo item, string key) =>
            item.Tags is not null && item.Tags.TryGetValue(key, out string value) ? value : null;
        private static bool Yes(string? value) => value is not null && value != "no" && value != "false" && value != "0";
        private static bool IsBuilding(OsmGeo o) => Yes(Tag(o, "building")) || Tag(o, "man_made") == "windmill";
        private static bool IsPart(OsmGeo o) => Yes(Tag(o, "building:part"));
        private static WaterKind? WaterType(OsmGeo o) =>
            Tag(o, "waterway") == "riverbank" || Tag(o, "water") is "river" or "canal" or "stream" or "ditch" or "rapids"
                ? WaterKind.River :
            Tag(o, "natural") == "water" || Tag(o, "landuse") is "reservoir" or "basin" ||
            Tag(o, "waterway") == "dock" || Tag(o, "natural") == "wetland" && Tag(o, "wetland") == "tidalflat"
                ? WaterKind.Standing : null;
        private static bool IsAreaFeature(OsmGeo o) => IsBuilding(o) || IsPart(o) || WaterType(o) is not null ||
            Tag(o, "man_made") == "bridge" || IsOpenCarPark(o) ||
            (Tag(o, "highway") is not null && Tag(o, "area") == "yes") ||
            Tag(o, "landuse") is not null || Tag(o, "natural") is "wood" or "grassland" or "scrub" or "sand" or "bare_rock" or "beach";

        // A car park that lies open at ground level. Cars below ground, on a roof or under one are not seen there.
        private static bool IsOpenCarPark(OsmGeo o) => Tag(o, "amenity") == "parking"
            && Tag(o, "parking") is null or "surface" or "street_side" or "lane" or "layby"
            && Tag(o, "location") != "underground"
            && !(int.TryParse(Tag(o, "layer"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int layer)
                && layer < 0);

        private static (bool, bool, WaterKind?, bool, (MapAreaKind, SurfaceClass)?) Meaning(OsmGeo o) =>
            (IsBuilding(o), IsPart(o), WaterType(o), Tag(o, "man_made") == "bridge", AreaClass(o));

        private void AddArea(OsmGeo item, string key, MapPolygon polygon)
        {
            var id = new FeatureId(key);
            if (Has(MapLayers.Buildings) && (IsBuilding(item) || IsPart(item)))
            {
                MapBuilding building = Building(item, id, polygon);
                if (IsPart(item)) parts.Add(building); else buildings.Add(building);
            }
            if (Has(MapLayers.Water) && WaterType(item) is WaterKind kind)
                water.Add(new WaterBody(id, kind, polygon.Outer, polygon.Holes.Select(h => (IEnumerable<GeoPoint>)h)));
            if (Has(MapLayers.Bridges) && Tag(item, "man_made") == "bridge")
                bridges.Add(new MapBridgeOutline { Id = id, Area = polygon, HeightMetres = Height(item, "height"), Layer = Integer(item, "layer") });
            if (AreaClass(item) is (MapAreaKind areaKind, SurfaceClass surface) && Has(LayerOf(areaKind)))
                areas.Add(new MapArea { Id = id, Area = polygon, Kind = areaKind, Class = surface });
        }

        private static (MapAreaKind, SurfaceClass)? AreaClass(OsmGeo item)
        {
            string? surface = Tag(item, "surface");
            SurfaceClass? explicitSurface = surface switch
            {
                "asphalt" => SurfaceClass.Asphalt, "concrete" or "concrete:plates" => SurfaceClass.Concrete,
                "grass" => SurfaceClass.Vegetation, "dirt" or "earth" or "ground" or "gravel" or "sand" => SurfaceClass.Soil,
                _ => null,
            };
            if (IsOpenCarPark(item)) return (MapAreaKind.Parking, explicitSurface ?? SurfaceClass.UnknownGround);
            if (Tag(item, "highway") is not null && Tag(item, "area") == "yes") return (MapAreaKind.Square, explicitSurface ?? SurfaceClass.UnknownGround);
            SurfaceClass? land = Tag(item, "landuse") switch
            {
                "forest" => SurfaceClass.Tree,
                "grass" or "meadow" or "farmland" or "orchard" or "vineyard" or "recreation_ground" => SurfaceClass.Vegetation,
                "residential" or "commercial" or "industrial" => SurfaceClass.BuiltUp,
                "construction" or "brownfield" or "quarry" => SurfaceClass.Soil,
                _ => Tag(item, "natural") switch
                {
                    "wood" => SurfaceClass.Tree, "grassland" or "scrub" => SurfaceClass.Vegetation,
                    "sand" or "bare_rock" or "beach" => SurfaceClass.Soil, _ => null,
                },
            };
            return land is SurfaceClass c ? (MapAreaKind.LandCover, explicitSurface ?? c) : null;
        }

        private MapBuilding Building(OsmGeo item, FeatureId id, MapPolygon polygon)
        {
            string? roofTag = Tag(item, "roof:shape");
            RoofShape? roof = roofTag switch
            {
                null => null, "flat" => RoofShape.Flat, "gabled" => RoofShape.Gabled,
                "hipped" => RoofShape.Hipped, "pyramidal" => RoofShape.Pyramidal, "skillion" => RoofShape.Skillion,
                "half-hipped" or "gambrel" or "mansard" => RoofShape.Hipped,
                "dome" or "onion" or "round" or "cone" => RoofShape.Pyramidal,
                "saltbox" => RoofShape.Gabled, _ => null,
            };
            bool approximated = roof is not null && roofTag is not ("flat" or "gabled" or "hipped" or "pyramidal" or "skillion");
            if (roofTag is not null && roof is null) { Invalid(item); Reject(item, "roof:shape"); }
            double? height = Height(item, "height");
            double? minHeight = Height(item, "min_height", true);
            if (height is not null && minHeight >= height) { Invalid(item); Reject(item, "height"); height = null; }
            return new MapBuilding
            {
                Id = id, Area = polygon,
                Type = Tag(item, "man_made") == "windmill" ? "windmill" : Tag(item, "building") ?? (Tag(item, "building:part") is string part && part != "yes" ? part : "yes"),
                HeightMetres = height, MinHeightMetres = minHeight,
                Levels = Levels(item, "building:levels", true),
                UndergroundLevels = Levels(item, "building:levels:underground", true), MinLevel = Levels(item, "building:min_level", true),
                Roof = roof, RoofIsApproximated = approximated, RoofHeightMetres = Height(item, "roof:height", true),
                RoofAngleDegrees = Number(item, "roof:angle", 0, 80, false),
                RoofDirectionDegrees = Number(item, "roof:direction", 0, 360, true),
                RoofLevels = Number(item, "roof:levels", 0, 200, true),
            };
        }

        private static MapBuilding CopyBuilding(MapBuilding b, string type, ImmutableArray<MapBuilding> children) => new()
        {
            Id = b.Id, Area = b.Area, Type = type, HeightMetres = b.HeightMetres, MinHeightMetres = b.MinHeightMetres,
            Levels = b.Levels, UndergroundLevels = b.UndergroundLevels, MinLevel = b.MinLevel, Roof = b.Roof, RoofIsApproximated = b.RoofIsApproximated,
            RoofHeightMetres = b.RoofHeightMetres, RoofAngleDegrees = b.RoofAngleDegrees,
            RoofDirectionDegrees = b.RoofDirectionDegrees, RoofLevels = b.RoofLevels, Parts = children,
        };

        private void AddWay(Way way, string key)
        {
            string? highway = Tag(way, "highway"), railway = Tag(way, "railway"), waterway = Tag(way, "waterway");
            MapWayKind kind;
            string? value;
            if (highway is not null && Tag(way, "area") != "yes") { kind = MapWayKind.Road; value = highway; }
            else if (railway is "rail" or "light_rail" or "narrow_gauge" or "tram") { kind = railway == "tram" ? MapWayKind.Tram : MapWayKind.Railway; value = railway; }
            else if (waterway is "stream" or "river" or "canal" or "ditch") { kind = MapWayKind.Waterway; value = waterway; }
            else return;
            if (!TryLine(way.Nodes, out var line)) { Broken(key); return; }
            bool bridge = Yes(Tag(way, "bridge"));
            lines.Add(new MapWay
            {
                Id = new FeatureId(key), Kind = kind, Class = value!, Line = line,
                WidthMetres = Height(way, "width"), Lanes = Levels(way, "lanes"), Bridge = bridge,
                Direction = kind == MapWayKind.Road ? DirectionOf(way) : WayDirection.Both,
                Tunnel = Yes(Tag(way, "tunnel")), Layer = Integer(way, "layer") ?? (bridge ? 1 : 0),
                MaxPhysicalHeightMetres = Height(way, "maxheight:physical"),
            });
        }

        // A tag wins over what the kind of road says without one; a value that means neither way only is both.
        private static WayDirection DirectionOf(Way way) => Tag(way, "oneway") switch
        {
            "yes" or "true" or "1" => WayDirection.Forward,
            "-1" or "reverse" => WayDirection.Backward,
            null when Tag(way, "highway") == "motorway" || Tag(way, "junction") == "roundabout" => WayDirection.Forward,
            _ => WayDirection.Both,
        };

        private void AddPoint(Node node, string key)
        {
            MapPointKind? kind = Tag(node, "natural") == "tree" ? MapPointKind.Tree :
                Tag(node, "power") == "generator" && Tag(node, "generator:source") == "wind" ? MapPointKind.WindTurbine :
                Tag(node, "man_made") == "windmill" ? MapPointKind.Windmill : null;
            if (kind is null || !Has(kind == MapPointKind.Tree ? MapLayers.Trees : MapLayers.WindPower)) return;
            if (!Point(node, out GeoPoint position)) { Broken(key); return; }
            points.Add(new MapPoint { Id = new FeatureId(key), Kind = kind.Value, Position = position,
                HeightMetres = Height(node, "height"), HubHeightMetres = Height(node, "height:hub"), RotorDiameterMetres = Height(node, "rotor:diameter") });
        }

        private double? Height(OsmGeo o, string key, bool allowZero = false)
        {
            double? value = MapTagValues.Height(Tag(o, key), counts, allowZero, Name(o));
            if (value is null) Reject(o, key);
            return value;
        }
        private int? Levels(OsmGeo o, string key, bool allowZero = false)
        {
            int? value = MapTagValues.Levels(Tag(o, key), counts, allowZero, Name(o));
            if (value is null) Reject(o, key);
            return value;
        }
        private void Reject(OsmGeo o, string key)
        {
            if (Tag(o, key) is string text) counts.Rejected?.Invoke($"{o.Type}/{o.Id}", key, text);
        }
        private int? Integer(OsmGeo o, string key)
        {
            string? text = Tag(o, key);
            if (text is null) return null;
            if (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value)) return value;
            Invalid(o); Reject(o, key); return null;
        }
        private double? Number(OsmGeo o, string key, double min, double max, bool includeMin)
        {
            string? text = Tag(o, key);
            if (text is null) return null;
            if (double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value) &&
                double.IsFinite(value) && (includeMin ? value >= min : value > min) && value < max) return value;
            Invalid(o); Reject(o, key); return null;
        }
        private void Invalid(OsmGeo o) => counts.Add("map.tag.invalid", "Some map details were ignored as unreadable ({0} values)", "Some map details were ignored as unreadable ({0} value)", example: Name(o));
        private void Broken(string key) => counts.Add("map.geometry.invalid", "Left out: {0} map shapes that are broken", "Left out: {0} map shape that is broken", example: key);
        private static string Name(OsmGeo o) => $"osm:{o.Type.ToString().ToLowerInvariant()}/{o.Id}";
        private void MissingWater(string key, string? name)
        {
            string body = (name is null ? key : $"{name} ({key})").Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);
            counts.Add("map.water.open." + key, $"Water may be missing: {body} has a gap in its outline ({{0}} parts)",
                $"Water may be missing: {body} has a gap in its outline ({{0}} part)");
        }

        private static bool Point(Node node, out GeoPoint point)
        {
            if (node.Latitude is double lat && node.Longitude is double lon && double.IsFinite(lat) && double.IsFinite(lon) && lat is >= -90 and <= 90 && lon is >= -180 and <= 180)
            { point = new GeoPoint(lat, lon); return true; }
            point = default; return false;
        }
        private bool TryLine(long[]? ids, out ImmutableArray<GeoPoint> line)
        {
            var result = ImmutableArray.CreateBuilder<GeoPoint>();
            if (ids is not null) foreach (long id in ids)
            {
                if (!nodes.TryGetValue(id, out Node? node) || !Point(node, out GeoPoint point)) { line = []; return false; }
                result.Add(point);
            }
            line = result.ToImmutable(); return line.Length >= 2;
        }
        private List<GeoPoint> Coordinates(long[]? ids, string key)
        {
            if (TryLine(ids, out var line)) return [.. line];
            Broken(key); return [];
        }

        private List<MapPolygon> RelationPolygons(Relation relation, string key, bool isWater)
        {
            var outer = Assemble(relation, key, false, isWater);
            var inner = Assemble(relation, key, true, false);
            var holes = outer.Select(_ => new List<ImmutableArray<GeoPoint>>()).ToArray();
            foreach (var hole in inner)
            {
                int index = outer.FindIndex(r => Contains(r, hole[0]));
                if (index >= 0) holes[index].Add([.. hole]); else Broken(key);
            }
            var polygons = new List<MapPolygon>();
            for (int i = 0; i < outer.Count; i++) polygons.Add(new MapPolygon { Outer = [.. outer[i]], Holes = [.. holes[i]] });
            return polygons;
        }

        private List<List<GeoPoint>> Assemble(Relation relation, string key, bool inner, bool isWater)
        {
            var segments = new List<List<long>>();
            foreach (RelationMember member in relation.Members ?? [])
            {
                if (member.Type != OsmGeoType.Way || (inner ? member.Role != "inner" : member.Role != "outer" && !string.IsNullOrEmpty(member.Role))) continue;
                if (!ways.TryGetValue(member.Id, out Way? way) || way.Nodes is null || way.Nodes.Length < 2)
                {
                    if (!isWater) Broken(key);
                    continue;
                }
                segments.Add([.. way.Nodes]);
            }
            var rings = new List<List<GeoPoint>>();
            while (segments.Count > 0)
            {
                List<long> chain = segments[0]; segments.RemoveAt(0);
                bool changed = true;
                while (chain[0] != chain[^1] && changed)
                {
                    changed = false;
                    for (int i = 0; i < segments.Count; i++)
                    {
                        List<long> s = segments[i];
                        if (chain[^1] == s[0]) chain.AddRange(s.Skip(1));
                        else if (chain[^1] == s[^1]) { s.Reverse(); chain.AddRange(s.Skip(1)); }
                        else if (chain[0] == s[^1]) chain.InsertRange(0, s.Take(s.Count - 1));
                        else if (chain[0] == s[0]) { s.Reverse(); chain.InsertRange(0, s.Take(s.Count - 1)); }
                        else continue;
                        segments.RemoveAt(i); changed = true; break;
                    }
                }
                List<GeoPoint> ring = Coordinates([.. chain], key);
                if (FinishRing(ring, key, isWater, Tag(relation, "name"))) rings.Add(ring);
            }
            return rings;
        }

        private bool FinishRing(List<GeoPoint> ring, string key, bool isWater, string? name)
        {
            if (ring.Count < 2) return false;
            if (ring[0] == ring[^1]) ring.RemoveAt(ring.Count - 1);
            else if (!isWater || box is not GeoBounds bounds || !CloseAtBox(ring, bounds))
            {
                if (isWater) MissingWater(key, name); else Broken(key);
                return false;
            }
            if (ring.Count >= 3 && ring.Distinct().Count() >= 3) return true;
            Broken(key); return false;
        }

        // The boundary runs from south-west eastwards, then north, west and south.
        private static bool CloseAtBox(List<GeoPoint> ring, GeoBounds b)
        {
            double width = b.EastDegrees - b.WestDegrees;
            if (width <= 0) width += 360;
            double height = b.NorthDegrees - b.SouthDegrees;
            if (height <= 0 || width <= 0) return false;
            double? start = Boundary(ring[^1], b, width, height), end = Boundary(ring[0], b, width, height);
            if (start is null || end is null) return false;
            double perimeter = 2 * (width + height), distance = (end.Value - start.Value + perimeter) % perimeter;
            // Pick the shorter edge path; a tie follows the stated boundary order.
            if (distance <= perimeter / 2) AddCorners(ring, b, width, height, start.Value, distance, true);
            else AddCorners(ring, b, width, height, start.Value, perimeter - distance, false);
            return true;
        }
        private static double? Boundary(GeoPoint p, GeoBounds b, double width, double height)
        {
            const double tolerance = 1e-7;
            double x = p.LongitudeDegrees - b.WestDegrees;
            if (x < -tolerance) x += 360;
            double y = p.LatitudeDegrees - b.SouthDegrees;
            if (x < -tolerance || x > width + tolerance || y < -tolerance || y > height + tolerance) return null;
            if (Math.Abs(y) <= tolerance) return Math.Clamp(x, 0, width);
            if (Math.Abs(x - width) <= tolerance) return width + Math.Clamp(y, 0, height);
            if (Math.Abs(y - height) <= tolerance) return width + height + width - Math.Clamp(x, 0, width);
            if (Math.Abs(x) <= tolerance) return (2 * width) + height + height - Math.Clamp(y, 0, height);
            return null;
        }
        private static void AddCorners(List<GeoPoint> ring, GeoBounds b, double w, double h, double start, double distance, bool forward)
        {
            double perimeter = 2 * (w + h);
            var corners = new (double Position, GeoPoint Point)[]
            {
                (0, new GeoPoint(b.SouthDegrees, b.WestDegrees)), (w, new GeoPoint(b.SouthDegrees, b.EastDegrees)),
                (w + h, new GeoPoint(b.NorthDegrees, b.EastDegrees)), ((2 * w) + h, new GeoPoint(b.NorthDegrees, b.WestDegrees)),
            };
            var selected = corners.Select(c => (c.Point, Distance: forward ? (c.Position - start + perimeter) % perimeter : (start - c.Position + perimeter) % perimeter))
                .Where(c => c.Distance > 1e-9 && c.Distance < distance - 1e-9).OrderBy(c => c.Distance);
            foreach (var corner in selected) ring.Add(corner.Point);
        }
        private static bool ContainsPolygon(MapPolygon outer, MapPolygon inner) =>
            inner.Outer.All(p => OnEdge(outer.Outer, p) || outer.Holes.Any(h => OnEdge(h, p))
                || (Contains(outer.Outer, p) && !outer.Holes.Any(h => Contains(h, p))));
        private static bool OnEdge(IReadOnlyList<GeoPoint> ring, GeoPoint p)
        {
            const double near = 1e-7; // degrees, the grain of the coordinates
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            {
                double ax = ring[j].LongitudeDegrees, ay = ring[j].LatitudeDegrees;
                double dx = ring[i].LongitudeDegrees - ax, dy = ring[i].LatitudeDegrees - ay;
                double square = (dx * dx) + (dy * dy);
                double t = square > 0 ? Math.Clamp((((p.LongitudeDegrees - ax) * dx) + ((p.LatitudeDegrees - ay) * dy)) / square, 0, 1) : 0;
                double ex = p.LongitudeDegrees - ax - (t * dx), ey = p.LatitudeDegrees - ay - (t * dy);
                if ((ex * ex) + (ey * ey) <= near * near) return true;
            }
            return false;
        }
        private static bool Contains(IReadOnlyList<GeoPoint> ring, GeoPoint p)
        {
            bool inside = false;
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            {
                GeoPoint a = ring[i], b = ring[j];
                if ((a.LatitudeDegrees > p.LatitudeDegrees) != (b.LatitudeDegrees > p.LatitudeDegrees) &&
                    p.LongitudeDegrees < ((b.LongitudeDegrees - a.LongitudeDegrees) * (p.LatitudeDegrees - a.LatitudeDegrees) / (b.LatitudeDegrees - a.LatitudeDegrees)) + a.LongitudeDegrees)
                    inside = !inside;
            }
            return inside;
        }
    }
}
