using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Rules;

internal sealed record HeightResult(
    Sourced<float>? UndersideUpMetres,
    Sourced<float> TopUpMetres,
    Sourced<RoofShape> Roof,
    Sourced<float> RoofHeightMetres,
    double? RoofDirectionDegrees,
    double FootprintAreaSquareMetres,
    ImmutableArray<PlanePoint> EnclosingRectangle);

internal static class HeightRule
{
    private const string Method = "height/1";

    // Tagged as lying wholly in the ground: no floor above it, floors below, no height and no roof.
    public static bool Underground(MapBuilding building) =>
        building is { Levels: 0, UndergroundLevels: > 0 }
        && building.HeightMetres is not (> 0 and <= 1000) && !HasRoof(building);

    // A roof that is tagged: a pitched shape, or a measure of one without a shape.
    private static bool HasRoof(MapBuilding building) =>
        building.RoofHeightMetres != 0 && building.Roof != RoofShape.Flat
        && (building.Roof.HasValue || building.RoofHeightMetres > 0 || building.RoofAngleDegrees is > 0 and < 80
            || building.RoofLevels is > 0 and <= 200);

    public static HeightResult Apply(MapBuilding building, string type, ImmutableArray<PlanePoint> outline,
        float baseUp, string sourceId, NoticeCounts counts)
    {
        ArgumentNullException.ThrowIfNull(building);
        ArgumentNullException.ThrowIfNull(counts);
        if (outline.IsDefaultOrEmpty || outline.Length < 3)
        {
            throw new ArgumentException("An outline needs at least three points.", nameof(outline));
        }

        (double area, double shorter, ImmutableArray<PlanePoint> rectangle) = Rectangle(outline);
        bool living = type is "house" or "detached" or "semidetached_house" or "terrace" or "residential" or "apartments" or "dormitory" or "farm";
        bool commercial = type is "office" or "commercial" or "retail" or "supermarket" or "school" or "university" or "hospital" or "hotel" or "public" or "civic" or "government" or "train_station";
        bool small = type is "garage" or "garages" or "carport" or "shed" or "hut" or "kiosk";
        bool industrial = type is "industrial" or "warehouse" or "hangar";
        bool religious = type is "church" or "cathedral" or "chapel";
        double floor = commercial ? 3.5 : 3.0;
        bool validHeight = building.HeightMetres is > 0 and <= 1000 && double.IsFinite(building.HeightMetres.Value);
        bool validMin = building.MinHeightMetres is >= 0 and <= 1000 && double.IsFinite(building.MinHeightMetres.Value);
        if (building.HeightMetres.HasValue && (!validHeight || (validMin && building.HeightMetres <= building.MinHeightMetres)))
        {
            validHeight = false;
            counts.Add("height.invalid", "building heights were invalid or contradicted a minimum height");
        }

        double? underside = validMin ? building.MinHeightMetres : building.MinLevel is >= 0 and <= 200 ? building.MinLevel.Value * floor : null;
        ValueOrigin undersideOrigin = validMin ? ValueOrigin.Tagged : ValueOrigin.DerivedFromLevels;
        if (validHeight && underside >= building.HeightMetres)
        {
            underside = Math.Max(0, building.HeightMetres!.Value - floor);
            undersideOrigin = ValueOrigin.Estimated;
            counts.Add("height.underside-adjusted", "undersides from levels were lowered to fit tagged heights");
        }

        bool roofHeight = building.RoofHeightMetres is > 0 && double.IsFinite(building.RoofHeightMetres.Value);
        bool roofAngle = building.RoofAngleDegrees is > 0 and < 80 && double.IsFinite(building.RoofAngleDegrees.Value);
        bool roofLevels = building.RoofLevels is > 0 and <= 200;
        bool noRoof = building.RoofHeightMetres == 0;
        bool anyRoofMeasure = !noRoof && (roofHeight || roofAngle || roofLevels);
        bool defaultGable = (living || (!small && !industrial && !religious && !commercial)) && area > 30 && area <= 400;
        RoofShape shape = noRoof ? RoofShape.Flat
            : building.Roof ?? (anyRoofMeasure || defaultGable ? RoofShape.Gabled : RoofShape.Flat);
        ValueOrigin shapeOrigin = noRoof || (building.Roof.HasValue && !building.RoofIsApproximated)
            ? ValueOrigin.Tagged : ValueOrigin.Estimated;
        if (shape == RoofShape.Flat && anyRoofMeasure)
        {
            counts.Add("height.roof-contradiction", "roof measurements contradicted a flat roof");
        }

        bool assumedRoof = shape != RoofShape.Flat && !anyRoofMeasure;
        double roof = shape == RoofShape.Flat ? 0 : roofHeight ? building.RoofHeightMetres!.Value
            : roofAngle ? shorter * 0.5 * Math.Tan(building.RoofAngleDegrees!.Value * Math.PI / 180)
            : roofLevels ? building.RoofLevels!.Value * 3 : Math.Clamp(shorter * 0.5 * Math.Tan(35 * Math.PI / 180), 1, 6);
        ValueOrigin roofOrigin = noRoof || (shape != RoofShape.Flat && anyRoofMeasure) ? ValueOrigin.Tagged : ValueOrigin.Estimated;

        bool validLevels = building.Levels is >= 1 and <= 200 || (building.Levels == 0 && HasRoof(building));
        double height;
        ValueOrigin heightOrigin;
        if (validHeight)
        {
            height = building.HeightMetres!.Value;
            heightOrigin = ValueOrigin.Tagged;
        }
        else if (validLevels)
        {
            height = building.Levels!.Value * floor + roof;
            heightOrigin = ValueOrigin.DerivedFromLevels;
        }
        else
        {
            heightOrigin = ValueOrigin.Estimated;
            height = type == "windmill" ? 15
                : small ? 3 + roof
                : type is "apartments" or "dormitory" ? 4 * floor + roof
                : living ? 2 * floor + roof
                : type is "retail" or "supermarket" ? 5 + roof
                : commercial ? 3 * floor + roof
                : industrial ? 8
                : religious ? 15
                : (area <= 30 ? 1 : area <= 400 ? 2 : 3) * floor + roof;
        }

        if (height <= (underside ?? 0))
        {
            height = (underside ?? 0) + floor;
            heightOrigin = ValueOrigin.Estimated;
            counts.Add("height.top-adjusted", "building tops were raised above their undersides");
        }

        double available = height - (underside ?? 0);
        if (validHeight && assumedRoof)
        {
            roof = Math.Min(roof, height * 0.5);
        }

        roof = Math.Min(roof, available);
        return new HeightResult(
            underside.HasValue ? new Sourced<float>((float)(baseUp + underside.Value), undersideOrigin, Method, sourceId, null) : null,
            new Sourced<float>((float)(baseUp + height), heightOrigin, Method, sourceId, null),
            new Sourced<RoofShape>(shape, shapeOrigin, Method, sourceId, null),
            new Sourced<float>((float)roof, roofOrigin, Method, sourceId, null),
            building.RoofDirectionDegrees, area, rectangle);
    }

    private static (double Area, double Shorter, ImmutableArray<PlanePoint> Rectangle) Rectangle(ImmutableArray<PlanePoint> points)
    {
        double twiceArea = 0;
        for (int i = 0; i < points.Length; i++)
        {
            PlanePoint a = points[i];
            PlanePoint b = points[(i + 1) % points.Length];
            twiceArea += (double)a.EastMetres * b.NorthMetres - (double)b.EastMetres * a.NorthMetres;
        }

        List<PlanePoint> sorted = points.Distinct().OrderBy(p => p.EastMetres).ThenBy(p => p.NorthMetres).ToList();
        List<PlanePoint> hull = [];
        foreach (PlanePoint point in sorted)
        {
            while (hull.Count >= 2 && Cross(hull[^2], hull[^1], point) <= 0)
            {
                hull.RemoveAt(hull.Count - 1);
            }

            hull.Add(point);
        }

        int lower = hull.Count;
        for (int i = sorted.Count - 2; i >= 0; i--)
        {
            PlanePoint point = sorted[i];
            while (hull.Count > lower && Cross(hull[^2], hull[^1], point) <= 0)
            {
                hull.RemoveAt(hull.Count - 1);
            }

            hull.Add(point);
        }

        if (hull.Count > 1)
        {
            hull.RemoveAt(hull.Count - 1);
        }

        double best = double.PositiveInfinity;
        double bestShorter = 0;
        ImmutableArray<PlanePoint> result = [];
        for (int i = 0; i < hull.Count; i++)
        {
            PlanePoint a = hull[i];
            PlanePoint b = hull[(i + 1) % hull.Count];
            double dx = b.EastMetres - a.EastMetres;
            double dy = b.NorthMetres - a.NorthMetres;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length == 0)
            {
                continue;
            }

            double ux = dx / length;
            double uy = dy / length;
            double minU = double.PositiveInfinity, maxU = double.NegativeInfinity;
            double minV = double.PositiveInfinity, maxV = double.NegativeInfinity;
            foreach (PlanePoint point in points)
            {
                double u = point.EastMetres * ux + point.NorthMetres * uy;
                double v = -point.EastMetres * uy + point.NorthMetres * ux;
                minU = Math.Min(minU, u); maxU = Math.Max(maxU, u);
                minV = Math.Min(minV, v); maxV = Math.Max(maxV, v);
            }

            double boxArea = (maxU - minU) * (maxV - minV);
            if (boxArea < best)
            {
                best = boxArea;
                bestShorter = Math.Min(maxU - minU, maxV - minV);
                result = [Point(minU, minV, ux, uy), Point(maxU, minV, ux, uy),
                    Point(maxU, maxV, ux, uy), Point(minU, maxV, ux, uy)];
            }
        }

        return (Math.Abs(twiceArea) * 0.5, bestShorter, result);
    }

    private static double Cross(PlanePoint a, PlanePoint b, PlanePoint c) =>
        ((double)b.EastMetres - a.EastMetres) * ((double)c.NorthMetres - a.NorthMetres)
        - ((double)b.NorthMetres - a.NorthMetres) * ((double)c.EastMetres - a.EastMetres);

    private static PlanePoint Point(double u, double v, double ux, double uy) =>
        new((float)(u * ux - v * uy), (float)(u * uy + v * ux));
}
