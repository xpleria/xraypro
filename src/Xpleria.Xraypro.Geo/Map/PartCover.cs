using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Map;

/// <summary>When the outline of a building is drawn beside its parts, and how high it then is.</summary>
internal static class PartCover
{
    /// <summary>The share of the outline from which the parts stand for the whole building.</summary>
    internal const double Whole = 0.9;

    private const int Lines = 256;

    /// <summary>
    /// The share of the outline, holes taken off, that the parts cover seen from above, overlaps counted once;
    /// measured along 256 lines from west to east.
    /// </summary>
    internal static double Share(MapPolygon outline, IEnumerable<MapBuilding> parts)
    {
        double south = outline.Outer.Min(p => p.LatitudeDegrees), north = outline.Outer.Max(p => p.LatitudeDegrees);
        MapPolygon[] areas = [.. parts.Where(p => !HeightRule.Underground(p)).Select(p => p.Area)];
        double inside = 0, covered = 0;
        for (int i = 0; i < Lines; i++)
        {
            double y = south + ((north - south) * (i + 0.5) / Lines);
            List<(double From, double To)> own = Crossed(outline, y);
            if (own.Count == 0)
            {
                continue;
            }

            inside += own.Sum(s => s.To - s.From);
            double reached = double.NegativeInfinity;
            foreach ((double from, double to) in areas.SelectMany(a => Crossed(a, y)).OrderBy(s => s.From))
            {
                double start = Math.Max(from, reached);
                if (to <= start)
                {
                    continue;
                }

                covered += own.Sum(s => Math.Max(0, Math.Min(s.To, to) - Math.Max(s.From, start)));
                reached = to;
            }
        }

        return inside > 0 ? covered / inside : 0;
    }

    // The stretches of the line at this latitude that lie inside the outline and outside its holes.
    private static List<(double From, double To)> Crossed(MapPolygon area, double latitude)
    {
        var at = new List<double>();
        foreach (IReadOnlyList<GeoPoint> ring in area.Holes.Select(h => (IReadOnlyList<GeoPoint>)h).Prepend(area.Outer))
        {
            for (int i = 0; i < ring.Count; i++)
            {
                GeoPoint a = ring[i], b = ring[(i + 1) % ring.Count];
                if ((a.LatitudeDegrees <= latitude) != (b.LatitudeDegrees <= latitude))
                {
                    at.Add(a.LongitudeDegrees + ((b.LongitudeDegrees - a.LongitudeDegrees)
                        * (latitude - a.LatitudeDegrees) / (b.LatitudeDegrees - a.LatitudeDegrees)));
                }
            }
        }

        at.Sort();
        var stretches = new List<(double From, double To)>(at.Count / 2);
        for (int i = 1; i < at.Count; i += 2)
        {
            stretches.Add((at[i - 1], at[i]));
        }

        return stretches;
    }

    /// <summary>
    /// Whether the height of an outline drawn beside its parts is dropped. A height that reaches the top of the
    /// highest part may mean that part: the levels say more then, or without them a lower estimate.
    /// </summary>
    internal static bool HeightMeansAPart(MapBuilding outline, IEnumerable<MapBuilding> parts)
    {
        if (outline.HeightMetres is not double height)
        {
            return false;
        }

        double east = 111_320 * Math.Cos(outline.Area.Outer[0].LatitudeDegrees * Math.PI / 180);
        var ignored = new NoticeCounts();
        float Top(MapBuilding building, double? tagged) => HeightRule.Apply(
            Copy(building, tagged),
            building.Type,
            [
                .. building.Area.Outer.Select(p => new PlanePoint(
                    (float)((p.LongitudeDegrees - outline.Area.Outer[0].LongitudeDegrees) * east),
                    (float)((p.LatitudeDegrees - outline.Area.Outer[0].LatitudeDegrees) * 111_320))),
            ],
            0, "cover", ignored).TopUpMetres.Value;

        float highest = parts.Where(p => !HeightRule.Underground(p) && p.Area.Outer.Length >= 3)
            .Select(p => Top(p, p.HeightMetres)).DefaultIfEmpty(float.PositiveInfinity).Max();
        return (float)height >= highest && (outline.Levels is >= 1 || Top(outline, null) <= height);
    }

    internal static MapBuilding Copy(MapBuilding b, double? height) => new()
    {
        Id = b.Id, Area = b.Area, Type = b.Type, HeightMetres = height, MinHeightMetres = b.MinHeightMetres,
        Levels = b.Levels, UndergroundLevels = b.UndergroundLevels, MinLevel = b.MinLevel, Roof = b.Roof,
        RoofIsApproximated = b.RoofIsApproximated, RoofHeightMetres = b.RoofHeightMetres,
        RoofAngleDegrees = b.RoofAngleDegrees, RoofDirectionDegrees = b.RoofDirectionDegrees,
        RoofLevels = b.RoofLevels,
    };
}
