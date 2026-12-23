using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Rules;

internal static class SurfaceRule
{
    // Invented; the same for a village and a city.
    public const float BuiltUpHeightMetres = 5;

    // Built-up areas come only where they stand for the buildings, below all other land cover, so that a park or a
    // wood in a town is seen. On a surface model they have no height of their own.
    public static IReadOnlyList<SurfacePatch> Build(
        MapData data, Func<GeoPoint, PlanePoint> toPlane, NoticeCounts counts, bool asAreas = false, bool onSurfaceModel = false)
    {
        List<(int Order, string Id, SurfacePatch Patch)> patches = [];
        foreach (MapArea area in data.Areas)
        {
            AddArea(area.Id, area.Kind == MapAreaKind.LandCover ? 0 : 2, area.Class,
                area.Area.Outer, area.Area.Holes);
        }

        foreach (var water in data.Water)
        {
            AddArea(water.Id, 1, SurfaceClass.Water, water.Outline, water.Islands);
        }

        foreach (MapWay way in data.Ways.Where(w => !w.Bridge && !w.Tunnel && w.Kind != MapWayKind.Waterway))
        {
            (double width, ValueOrigin origin) = Width(way);
            for (int i = 1; i < way.Line.Length; i++)
            {
                PlanePoint a = toPlane(way.Line[i - 1]);
                PlanePoint b = toPlane(way.Line[i]);
                double dx = b.EastMetres - a.EastMetres;
                double dy = b.NorthMetres - a.NorthMetres;
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (!(length > 0) || !double.IsFinite(length))
                {
                    counts.Add("surface.degenerate", "Left out: {0} land or water shapes too small or broken to use", "Left out: {0} land or water shape too small or broken to use", example: way.Id.Value);
                    continue;
                }

                // Each piece reaches half a width past an inner point, so that bends stay closed.
                float ex = (float)(dx * width / (2 * length)), ey = (float)(dy * width / (2 * length));
                a = i > 1 ? new PlanePoint(a.EastMetres - ex, a.NorthMetres - ey) : a;
                b = i < way.Line.Length - 1 ? new PlanePoint(b.EastMetres + ex, b.NorthMetres + ey) : b;
                float x = (float)(-dy * width / (2 * length));
                float y = (float)(dx * width / (2 * length));
                ImmutableArray<PlanePoint> ring = [new(a.EastMetres + x, a.NorthMetres + y),
                    new(a.EastMetres - x, a.NorthMetres - y), new(b.EastMetres - x, b.NorthMetres - y),
                    new(b.EastMetres + x, b.NorthMetres + y)];
                patches.Add((way.Kind == MapWayKind.Road ? 4 : 3, way.Id.Value,
                    new SurfacePatch { Id = way.Id, Class = WayClass(way), Outline = ring, OutlineOrigin = origin }));
            }
        }

        return patches.OrderBy(p => p.Order).ThenBy(p => p.Id, StringComparer.Ordinal).Select(p => p.Patch).ToArray();

        void AddArea(FeatureId id, int order, SurfaceClass surface, ImmutableArray<GeoPoint> outer,
            ImmutableArray<ImmutableArray<GeoPoint>> holes)
        {
            ImmutableArray<PlanePoint> ring = Orient([.. outer.Select(toPlane)], true, counts, id.Value);
            if (ring.IsEmpty)
            {
                return;
            }

            ImmutableArray<ImmutableArray<PlanePoint>> fixedHoles = [.. holes.Select(h => Orient([.. h.Select(toPlane)], false, counts, id.Value)).Where(h => !h.IsEmpty)];
            if (surface == SurfaceClass.BuiltUp && asAreas)
            {
                patches.Add((-1, id.Value, new SurfacePatch
                {
                    Id = id, Class = surface, Outline = ring, Holes = fixedHoles, OutlineOrigin = ValueOrigin.Tagged,
                    MeanObjectHeightMetres = onSurfaceModel ? null : BuiltUpHeightMetres,
                }));
                return;
            }

            if (surface == SurfaceClass.BuiltUp)
            {
                // On a surface model the buildings are in the heights and are not added one by one.
                counts.Add("surface.builtup-skipped",
                    onSurfaceModel ? "{0} built-up areas are not used as such" : "{0} built-up areas are not used as such; only the buildings mapped in them are shown",
                    onSurfaceModel ? "{0} built-up area is not used as such" : "{0} built-up area is not used as such; only the buildings mapped in it are shown",
                    example: id.Value);
                return;
            }

            patches.Add((order, id.Value, new SurfacePatch { Id = id, Class = surface,
                Outline = ring, Holes = fixedHoles, OutlineOrigin = ValueOrigin.Tagged }));
        }
    }

    internal static ImmutableArray<PlanePoint> Orient(ImmutableArray<PlanePoint> input, bool counterClockwise, NoticeCounts counts, string? example = null)
    {
        List<PlanePoint> points = [];
        foreach (PlanePoint point in input)
        {
            if (!float.IsFinite(point.EastMetres) || !float.IsFinite(point.NorthMetres))
            {
                counts.Add("surface.degenerate", "Left out: {0} land or water shapes too small or broken to use", "Left out: {0} land or water shape too small or broken to use", example: example);
                return [];
            }

            if (points.Count == 0 || points[^1] != point)
            {
                points.Add(point);
            }
        }

        if (points.Count > 1 && points[0] == points[^1])
        {
            points.RemoveAt(points.Count - 1);
        }

        double area = 0;
        for (int i = 0; i < points.Count; i++)
        {
            PlanePoint a = points[i];
            PlanePoint b = points[(i + 1) % points.Count];
            area += (double)a.EastMetres * b.NorthMetres - (double)b.EastMetres * a.NorthMetres;
        }

        if (points.Count < 3 || area == 0)
        {
            counts.Add("surface.degenerate", "Left out: {0} land or water shapes too small or broken to use", "Left out: {0} land or water shape too small or broken to use", example: example);
            return [];
        }

        if ((area > 0) != counterClockwise)
        {
            points.Reverse();
        }

        return [.. points];
    }

    // PropSource in World keeps a copy of these widths, because it may not use this module: change both together.
    internal static (double Width, ValueOrigin Origin) Width(MapWay way)
    {
        if (way.WidthMetres is > 0 && double.IsFinite(way.WidthMetres.Value))
        {
            return (way.WidthMetres.Value, ValueOrigin.Tagged);
        }

        if (way.Lanes is > 0)
        {
            return (way.Lanes.Value * 3.25, ValueOrigin.Estimated);
        }

        double width = way.Kind switch
        {
            MapWayKind.Tram => 3,
            MapWayKind.Railway => 4,
            _ when way.Class.EndsWith("_link", StringComparison.Ordinal) => 5,
            _ => way.Class switch
            {
                "motorway" => 12, "trunk" => 10, "primary" => 8, "secondary" => 7,
                "tertiary" => 6.5, "unclassified" or "residential" => 5.5,
                "living_street" or "pedestrian" => 5, "track" => 3, "cycleway" => 2.5,
                "footway" or "path" or "steps" or "bridleway" => 2, _ => 4,
            },
        };
        return (width, ValueOrigin.Estimated);
    }

    internal static SurfaceClass WayClass(MapWay way) => way.Kind switch
    {
        MapWayKind.Waterway => SurfaceClass.Water,
        MapWayKind.Railway or MapWayKind.Tram => SurfaceClass.Concrete,
        _ when way.Class is "track" or "path" or "bridleway" => SurfaceClass.Soil,
        _ => SurfaceClass.Asphalt,
    };
}
