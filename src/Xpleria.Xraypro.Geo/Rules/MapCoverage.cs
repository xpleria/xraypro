using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Rules;

/// <summary>
/// The share of an area that no map object touches or covers, counted in square cells. A map that ends inside the
/// area looks like empty land; this is how it can be told. The answer depends only on what is passed in.
/// </summary>
internal static class MapCoverage
{
    private const double MetresPerDegree = 111_320;

    // 300 square kilometres in cells of 500 m: a circle of 10 km radius has about 1250. Smaller areas are not
    // checked, because the two cases did not separate there. An extract keeps the whole of a way or a surface that
    // starts inside its border, so just beyond the border there is still something in many cells.
    private const int FewestCells = 1_200;

    /// <summary>
    /// The notice for a wide area of which a part has no map data, or nothing. The limit lies between what was
    /// counted on one real extract: at most 0.8 percent for squares of 20 km inside it, at least 40 across its border.
    /// </summary>
    public static Notice? Describe(GeoBounds bounds, Func<GeoPoint, bool> inside, IReadOnlyList<MapData> maps)
    {
        (double share, int cells) = Count(bounds, inside, maps, 500);

        // Rounded down: more may be hidden, by a lake or a wood that reaches over the edge of the map.
        return cells >= FewestCells && share > 0.03
            ? new Notice("map.no-data", share < 1
                ? FormattableString.Invariant(
                    $"At least {Math.Floor(100 * share):0} % of the area has no map data; it is treated as open land.")
                : "The area has no map data; it is treated as open land.")
            : null;
    }

    internal static (double Share, int Cells) Count(
        GeoBounds bounds, Func<GeoPoint, bool> inside, IReadOnlyList<MapData> maps, double cellMetres)
    {
        double middle = (bounds.SouthDegrees + bounds.NorthDegrees) / 2 * Math.PI / 180;
        double height = cellMetres / MetresPerDegree, width = height / Math.Cos(middle);
        int columns = Math.Max(1, (int)Math.Ceiling((bounds.EastDegrees - bounds.WestDegrees) / width));
        int rows = Math.Max(1, (int)Math.Ceiling((bounds.NorthDegrees - bounds.SouthDegrees) / height));
        var covered = new bool[columns * rows];

        (double X, double Y) Cell(GeoPoint p) =>
            ((p.LongitudeDegrees - bounds.WestDegrees) / width, (p.LatitudeDegrees - bounds.SouthDegrees) / height);

        void Mark(double x, double y)
        {
            if (x >= 0 && y >= 0 && x < columns && y < rows)
            {
                covered[((int)y * columns) + (int)x] = true;
            }
        }

        // Points every half cell along the line.
        void Line(IReadOnlyList<GeoPoint> line, bool closed)
        {
            for (int i = 0; i < line.Count; i++)
            {
                (double x, double y) = Cell(line[i]);
                Mark(x, y);
                if (i == line.Count - 1 && !closed)
                {
                    break;
                }

                (double toX, double toY) = Cell(line[(i + 1) % line.Count]);
                int steps = (int)Math.Min(2 * Math.Ceiling(Math.Max(Math.Abs(toX - x), Math.Abs(toY - y))), 10_000);
                for (int step = 1; step < steps; step++)
                {
                    Mark(x + ((toX - x) * step / steps), y + ((toY - y) * step / steps));
                }
            }
        }

        // The outline, and every cell whose centre it holds: row by row, between each pair of crossings.
        void Area(IReadOnlyList<GeoPoint> outer)
        {
            Line(outer, closed: true);
            var ring = outer.Select(Cell).ToArray();
            var crossings = new List<double>();
            int first = Math.Max(0, (int)ring.Min(p => p.Y)), last = Math.Min(rows - 1, (int)ring.Max(p => p.Y));
            for (int row = first; row <= last; row++)
            {
                double y = row + 0.5;
                crossings.Clear();
                for (int i = 0; i < ring.Length; i++)
                {
                    (double ax, double ay) = ring[i];
                    (double bx, double by) = ring[(i + 1) % ring.Length];
                    if (ay <= y != by <= y)
                    {
                        crossings.Add(ax + ((bx - ax) * (y - ay) / (by - ay)));
                    }
                }

                crossings.Sort();
                for (int i = 0; i + 1 < crossings.Count; i += 2)
                {
                    for (int column = Math.Max(0, (int)Math.Ceiling(crossings[i] - 0.5));
                        column < columns && column + 0.5 <= crossings[i + 1];
                        column++)
                    {
                        covered[(row * columns) + column] = true;
                    }
                }
            }
        }

        foreach (MapData map in maps)
        {
            foreach (MapArea area in map.Areas)
            {
                Area(area.Area.Outer);
            }

            foreach (WaterBody water in map.Water)
            {
                Area(water.Outline);
            }

            foreach (MapBuilding building in map.Buildings)
            {
                Area(building.Area.Outer);
            }

            foreach (MapWay way in map.Ways)
            {
                Line(way.Line, closed: false);
            }

            foreach (var line in map.Coastlines)
            {
                Line(line, closed: false);
            }

            foreach (MapPoint point in map.Points)
            {
                (double x, double y) = Cell(point.Position);
                Mark(x, y);
            }
        }

        int asked = 0, empty = 0;
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                var centre = new GeoPoint(
                    bounds.SouthDegrees + ((row + 0.5) * height), bounds.WestDegrees + ((column + 0.5) * width));
                if (inside(centre))
                {
                    asked++;
                    empty += covered[(row * columns) + column] ? 0 : 1;
                }
            }
        }

        return (asked == 0 ? 0 : (double)empty / asked, asked);
    }
}
