using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Demo;

/// <summary>
/// Draws the map in the pixels of an image, so that both can be laid over each other. Everything is drawn where its
/// foot would appear on the reference height of the image. The image shows higher ground a little nearer to the radar.
/// </summary>
internal static class MapDrawing
{
    public static string Draw(MapData map, ImageGrid grid)
    {
        var svg = new StringBuilder();
        void Line(FormattableString text) => svg.AppendLine(text.ToString(CultureInfo.InvariantCulture));
        void Area(FeatureId id, string colour, ImmutableArray<GeoPoint> outer, ImmutableArray<ImmutableArray<GeoPoint>> holes) =>
            Line($"<path id=\"{id.Value}\" fill=\"{colour}\" d=\"{Path(grid, outer, true)}{string.Concat(holes.Select(h => Path(grid, h, true)))}\"/>");

        Line($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{grid.Columns}\" height=\"{grid.Rows}\" viewBox=\"0 0 {grid.Columns} {grid.Rows}\" fill-rule=\"evenodd\">");
        Line($"<desc>Map data © OpenStreetMap contributors, ODbL 1.0, https://www.openstreetmap.org/copyright</desc>");
        Line($"<rect width=\"100%\" height=\"100%\" fill=\"#f4f1ea\"/>");
        foreach (MapArea area in map.Areas.OrderBy(a => a.Kind))
        {
            Area(area.Id, Colour(area.Class), area.Area.Outer, area.Area.Holes);
        }

        foreach (WaterBody water in map.Water)
        {
            Area(water.Id, "#9cc3e0", water.Outline, water.Islands);
        }

        foreach (MapWay way in map.Ways.Where(w => !w.Tunnel).OrderBy(w => w.Layer))
        {
            (string colour, double metres) = way.Kind switch
            {
                MapWayKind.Waterway => ("#9cc3e0", 2),
                MapWayKind.Railway or MapWayKind.Tram => ("#7a7a7a", 1.5),
                _ => way.Class is "footway" or "path" or "steps" or "cycleway" or "track" or "bridleway"
                    ? ("#d8c9ae", 1.5)
                    : ("#ffffff", way.WidthMetres ?? 6),
            };
            Line($"<path fill=\"none\" stroke=\"{colour}\" stroke-width=\"{metres / grid.PixelSpacingMetres:0.##}\" stroke-linejoin=\"round\" d=\"{Path(grid, way.Line, false)}\"/>");
        }

        Line($"<g stroke=\"#5b4636\" stroke-width=\"{0.4 / grid.PixelSpacingMetres:0.##}\">");
        foreach (MapBuilding building in map.Buildings)
        {
            Area(building.Id, "#c9a58c", building.Area.Outer, building.Area.Holes);
        }

        Line($"</g>");
        foreach (MapPoint point in map.Points)
        {
            PixelPosition at = grid.ToPixel(point.Position);
            Line($"<circle cx=\"{at.Column:0.#}\" cy=\"{at.Row:0.#}\" r=\"{2 / grid.PixelSpacingMetres:0.#}\" fill=\"#5f9e5f\"/>");
        }

        Line($"</svg>");
        return svg.ToString();
    }

    private static string Path(ImageGrid grid, ImmutableArray<GeoPoint> points, bool closed)
    {
        var path = new StringBuilder();
        foreach (GeoPoint point in points)
        {
            PixelPosition at = grid.ToPixel(point);
            path.Append(CultureInfo.InvariantCulture, $"{(path.Length == 0 ? 'M' : 'L')}{at.Column:0.#} {at.Row:0.#}");
        }

        return closed ? path.Append('Z').ToString() : path.ToString();
    }

    private static string Colour(SurfaceClass surface) => surface switch
    {
        SurfaceClass.Vegetation => "#d3e4bd",
        SurfaceClass.Tree => "#a9cc98",
        SurfaceClass.Water => "#9cc3e0",
        SurfaceClass.Soil => "#e8dcc0",
        SurfaceClass.Asphalt or SurfaceClass.Concrete => "#dddddd",
        _ => "#ebe6dc",
    };
}
