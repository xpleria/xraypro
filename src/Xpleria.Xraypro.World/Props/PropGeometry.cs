using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.World.Props;

// Metres east and north of one place, on a flat plane that is good for a few kilometres.
internal readonly record struct Near(double Latitude, double Longitude, double MetresEast)
{
    public static Near Of(GeoPoint point) => new(
        point.LatitudeDegrees, point.LongitudeDegrees, PropCells.MetresPerDegreeEast(point.LatitudeDegrees));

    public (double X, double Y) To(GeoPoint point) => (
        Math.IEEERemainder(point.LongitudeDegrees - Longitude, 360) * MetresEast,
        (point.LatitudeDegrees - Latitude) * PropCells.MetresPerDegree);

    public GeoPoint At(double x, double y) => new(
        Latitude + (y / PropCells.MetresPerDegree), PropCells.Normalize(Longitude + (x / MetresEast)));
}

// What one map object is within one cell: the sides of its outlines that come near the cell, and whether
// the middle of the cell lies inside it. Degrees east are counted from a longitude of the object.
internal sealed class Piece<T>(T item, double reference, double middleEast, double middleNorth, bool middleInside)
{
    private readonly List<(double East, double North, double ToEast, double ToNorth)> _sides = [];

    public T Item => item;

    public void Add((double East, double North) from, (double East, double North) to) =>
        _sides.Add((from.East, from.North, to.East, to.North));

    // The place is inside if the way from the middle of the cell to it crosses the outlines an even number of
    // times and the middle is inside, or an odd number of times and the middle is outside.
    public bool Inside(GeoPoint point)
    {
        double east = Math.IEEERemainder(point.LongitudeDegrees - reference, 360), north = point.LatitudeDegrees;
        bool inside = middleInside;
        foreach ((double ax, double ay, double bx, double by) in _sides)
        {
            if ((Turn(middleEast, middleNorth, east, north, ax, ay) > 0)
                    != (Turn(middleEast, middleNorth, east, north, bx, by) > 0)
                && (Turn(ax, ay, bx, by, middleEast, middleNorth) > 0) != (Turn(ax, ay, bx, by, east, north) > 0))
            {
                inside = !inside;
            }
        }

        return inside;
    }

    // Metres to the nearest side near the cell; infinite if there is none.
    public double Distance(GeoPoint point)
    {
        double east = Math.IEEERemainder(point.LongitudeDegrees - reference, 360), north = point.LatitudeDegrees;
        double scale = PropCells.MetresPerDegreeEast(north), best = double.PositiveInfinity;
        foreach ((double ax, double ay, double bx, double by) in _sides)
        {
            double x = (ax - east) * scale, y = (ay - north) * PropCells.MetresPerDegree;
            double dx = (bx - ax) * scale, dy = (by - ay) * PropCells.MetresPerDegree, length = (dx * dx) + (dy * dy);
            double along = length > 0 ? Math.Clamp(-((x * dx) + (y * dy)) / length, 0, 1) : 0;
            double px = x + (along * dx), py = y + (along * dy);
            best = Math.Min(best, Math.Sqrt((px * px) + (py * py)));
        }

        return best;
    }

    // Whether a node of a side near the cell is closer than this.
    public bool NodeWithin(GeoPoint point, double metres)
    {
        double east = Math.IEEERemainder(point.LongitudeDegrees - reference, 360), north = point.LatitudeDegrees;
        double scale = PropCells.MetresPerDegreeEast(north);
        bool Close(double u, double v)
        {
            double x = (u - east) * scale, y = (v - north) * PropCells.MetresPerDegree;
            return (x * x) + (y * y) < metres * metres;
        }

        foreach ((double ax, double ay, double bx, double by) in _sides)
        {
            if (Close(ax, ay) || Close(bx, by))
            {
                return true;
            }
        }

        return false;
    }

    private static double Turn(double ax, double ay, double bx, double by, double x, double y) =>
        ((bx - ax) * (y - ay)) - ((by - ay) * (x - ax));
}

// The map objects near each cell of the requested area.
internal sealed class Cells<T>(GeoBounds area)
{
    private readonly Dictionary<(int Band, int Column), List<Piece<T>>> _cells = [];

    public IEnumerable<KeyValuePair<(int Band, int Column), List<Piece<T>>>> All =>
        _cells.OrderBy(c => c.Key.Band).ThenBy(c => c.Key.Column);

    public IReadOnlyList<Piece<T>> At(GeoPoint point)
    {
        int band = PropCells.Band(point.LatitudeDegrees);
        return _cells.TryGetValue((band, PropCells.Column(band, point.LongitudeDegrees)), out List<Piece<T>>? found)
            ? found
            : [];
    }

    // Puts the object into every cell that one of its sides comes near, by the margin, and, if its outlines
    // are closed, into every cell inside them.
    public void Add(T item, IReadOnlyList<ImmutableArray<GeoPoint>> rings, bool closed, double margin)
    {
        if (rings.Count == 0 || rings[0].IsDefaultOrEmpty)
        {
            return;
        }

        double reference = rings[0][0].LongitudeDegrees, grown = (margin + 1) / PropCells.MetresPerDegree;
        double width = area.EastDegrees >= area.WestDegrees
            ? area.EastDegrees - area.WestDegrees
            : area.EastDegrees + 360 - area.WestDegrees;
        int low = PropCells.Band(area.SouthDegrees), high = PropCells.Band(area.NorthDegrees);
        var sides = new Dictionary<(int Band, int Column), List<((double, double) From, (double, double) To)>>();
        var crossings = new Dictionary<int, List<double>>();
        double south = 90, north = -90, west = 0, east = 0;
        foreach (ImmutableArray<GeoPoint> ring in rings)
        {
            if (ring.IsDefaultOrEmpty)
            {
                continue;
            }

            (double East, double North)[] points =
            [
                .. ring.Select(p =>
                    (Math.IEEERemainder(p.LongitudeDegrees - reference, 360), p.LatitudeDegrees)),
            ];
            for (int i = closed ? 0 : 1; i < Math.Max(points.Length, closed ? 0 : 2); i++)
            {
                (double East, double North) from = points[i == 0 ? ^1 : i - 1], to = points[Math.Min(i, points.Length - 1)];
                double bottom = Math.Min(from.North, to.North), top = Math.Max(from.North, to.North);
                double left = Math.Min(from.East, to.East), right = Math.Max(from.East, to.East);
                south = Math.Min(south, bottom);
                north = Math.Max(north, top);
                west = Math.Min(west, left);
                east = Math.Max(east, right);

                double sideways = (margin + 1)
                    / PropCells.MetresPerDegreeEast(Math.Max(Math.Abs(bottom), Math.Abs(top)));
                int last = Math.Min(high, PropCells.Band(top + grown));
                for (int band = Math.Max(low, PropCells.Band(bottom - grown)); band <= last; band++)
                {
                    foreach (int column in Columns(band, reference + left - sideways, right - left + (2 * sideways), width))
                    {
                        if (!sides.TryGetValue((band, column), out var list))
                        {
                            sides.Add((band, column), list = []);
                        }

                        list.Add((from, to));
                    }
                }

                if (!closed)
                {
                    continue;
                }

                // Where this side crosses the middle latitude of each band.
                for (int band = Math.Max(low, PropCells.Band(bottom)); band <= Math.Min(high, PropCells.Band(top)); band++)
                {
                    double middle = PropCells.South(band) + (PropCells.BandDegrees / 2);
                    if ((from.North > middle) != (to.North > middle))
                    {
                        if (!crossings.TryGetValue(band, out List<double>? list))
                        {
                            crossings.Add(band, list = []);
                        }

                        list.Add(from.East + ((middle - from.North) * (to.East - from.East) / (to.North - from.North)));
                    }
                }
            }
        }

        double margins = (margin + 1) / PropCells.MetresPerDegreeEast(Math.Max(Math.Abs(south), Math.Abs(north)));
        int end = Math.Min(high, PropCells.Band(north + grown));
        for (int band = Math.Max(low, PropCells.Band(south - grown)); band <= end; band++)
        {
            double[] over = crossings.TryGetValue(band, out List<double>? found) ? [.. found.Order()] : [];
            double middleNorth = PropCells.South(band) + (PropCells.BandDegrees / 2);
            double step = 360.0 / PropCells.Columns(band);
            foreach (int column in Columns(band, reference + west - margins, east - west + (2 * margins), width))
            {
                double middleEast = Math.IEEERemainder((column * step) - 180 + (step / 2) - reference, 360);
                int before = Array.BinarySearch(over, middleEast);
                bool inside = ((before < 0 ? ~before : before) & 1) == 1;
                bool near = sides.TryGetValue((band, column), out var list);
                if (!near && !inside)
                {
                    continue;
                }

                var piece = new Piece<T>(item, reference, middleEast, middleNorth, inside);
                foreach (((double, double) from, (double, double) to) in list ?? [])
                {
                    piece.Add(from, to);
                }

                if (!_cells.TryGetValue((band, column), out List<Piece<T>>? cell))
                {
                    _cells.Add((band, column), cell = []);
                }

                cell.Add(piece);
            }
        }
    }

    // The columns of a band that a span of longitudes and the requested area both touch.
    private IEnumerable<int> Columns(int band, double west, double span, double areaWidth)
    {
        int columns = PropCells.Columns(band);
        (int asked, int askedCount) = PropCells.Span(band, area.WestDegrees, areaWidth);
        (int from, int count) = PropCells.Span(band, west, span);
        for (int i = 0; i < count; i++)
        {
            int column = (from + i) % columns;
            if (PropCells.Modulo(column - asked, columns) < askedCount)
            {
                yield return column;
            }
        }
    }
}
