using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Map;

// The sea inside a rectangle, from coast lines that have the land on their left. A rectangle does not cross the
// longitude 180; coast lines may.
internal static class SeaBuilder
{
    // Ends this near to the edge of the extract count as on it, in degrees.
    private const double AtTheEdge = 1e-7;

    internal sealed record Part(ImmutableArray<GeoPoint> Outline, ImmutableArray<ImmutableArray<GeoPoint>> Islands);

    // Undecided counts what left places of the cell as land although they may be sea.
    internal sealed record Sea(ImmutableArray<Part> Parts, int Undecided);

    // Points are placed on cell edges at multiples of this, in degrees, so that two cells that share an edge
    // share its points, also after a conversion to other coordinates.
    private const double EdgeStep = 0.005;

    private readonly record struct Point(double X, double Y);

    private sealed record Rectangle(double West, double South, double East, double North)
    {
        public double Width => East - West;

        public double Height => North - South;

        // The way along the edge, clockwise from the north-west corner.
        public double Along(Point p)
        {
            double top = Math.Abs(p.Y - North), right = Math.Abs(p.X - East);
            double bottom = Math.Abs(p.Y - South), left = Math.Abs(p.X - West);
            double nearest = Math.Min(Math.Min(top, right), Math.Min(bottom, left));
            return nearest == top ? p.X - West
                : nearest == right ? Width + (North - p.Y)
                : nearest == bottom ? Width + Height + (East - p.X)
                : (2 * Width) + Height + (p.Y - South);
        }

        public double Around => 2 * (Width + Height);

        public IEnumerable<(double At, Point Corner)> Corners =>
        [
            (Width, new Point(East, North)), (Width + Height, new Point(East, South)),
            ((2 * Width) + Height, new Point(West, South)), (Around, new Point(West, North)),
        ];

        public bool Holds(Point p) => p.X >= West && p.X <= East && p.Y >= South && p.Y <= North;
    }

    public static Sea Build(IEnumerable<ImmutableArray<GeoPoint>> ways, GeoBounds cell, GeoBounds? extract) =>
        Build(() => Join(ways), [cell], extract)[0];

    // The chains are read once, however many cells are asked for.
    public static Sea[] Build(
        Func<IEnumerable<ImmutableArray<GeoPoint>>> chains, IReadOnlyList<GeoBounds> cells, GeoBounds? extract)
    {
        Cell?[] work = [.. cells.Select(c => Cell.Of(c, extract))];
        foreach (ImmutableArray<GeoPoint> line in chains())
        {
            bool broken = line[0] != line[^1] && (Within(line[0], extract) || Within(line[^1], extract));
            foreach (Cell? cell in work)
            {
                cell?.Add(line, broken);
            }
        }

        return [.. work.Select(cell => cell?.Finish() ?? new Sea([], 0))];
    }

    // Lines joined end to start; lines that nothing leads into come first, what is then left are rings.
    public static List<ImmutableArray<GeoPoint>> Join(IEnumerable<ImmutableArray<GeoPoint>> ways)
    {
        ImmutableArray<GeoPoint>[] coasts = [.. ways.Where(w => w.Length >= 2)];
        var starting = new Dictionary<GeoPoint, int>();
        var ended = new HashSet<GeoPoint>();
        for (int i = 0; i < coasts.Length; i++)
        {
            starting.TryAdd(coasts[i][0], i);
            ended.Add(coasts[i][^1]);
        }

        var used = new bool[coasts.Length];
        var chains = new List<ImmutableArray<GeoPoint>>();

        void Follow(int first)
        {
            var points = ImmutableArray.CreateBuilder<GeoPoint>();
            points.Add(coasts[first][0]);
            for (int i = first; !used[i];)
            {
                used[i] = true;
                points.AddRange(coasts[i].AsSpan()[1..]);
                if (!starting.TryGetValue(coasts[i][^1], out i))
                {
                    break;
                }
            }

            chains.Add(points.ToImmutable());
        }

        for (int i = 0; i < coasts.Length; i++)
        {
            if (!used[i] && !ended.Contains(coasts[i][0]))
            {
                Follow(i);
            }
        }

        for (int i = 0; i < coasts.Length; i++)
        {
            if (!used[i])
            {
                Follow(i);
            }
        }

        return chains;
    }

    // What one rectangle has gathered from the chains.
    private sealed class Cell
    {
        private readonly Rectangle _rectangle;
        private readonly List<List<Point>> _crossing = [];
        private readonly List<List<Point>> _rings = [];

        // The nearest coast to the east, north, west and south of the middle, and whether it has the middle at sea.
        private readonly double[] _nearest = [.. Enumerable.Repeat(double.PositiveInfinity, 4)];
        private readonly bool[] _atSea = new bool[4];
        private int _broken;
        private bool _any;

        private Cell(Rectangle rectangle) => _rectangle = rectangle;

        public static Cell? Of(GeoBounds cell, GeoBounds? extract)
        {
            double south = cell.SouthDegrees, north = cell.NorthDegrees, west = cell.WestDegrees, east = cell.EastDegrees;
            if (extract is GeoBounds box)
            {
                south = Math.Max(south, box.SouthDegrees);
                north = Math.Min(north, box.NorthDegrees);
                // An extract across the longitude 180 does not narrow the cell.
                if (box.EastDegrees >= box.WestDegrees)
                {
                    west = Math.Max(west, box.WestDegrees);
                    east = Math.Min(east, box.EastDegrees);
                }
            }

            return south < north && west < east ? new Cell(new Rectangle(west, south, east, north)) : null;
        }

        public void Add(ImmutableArray<GeoPoint> line, bool broken)
        {
            _any = true;
            double middle = (_rectangle.West + _rectangle.East) / 2, before = middle;
            var chain = new List<Point>(line.Length);
            foreach (GeoPoint point in line)
            {
                before = point.LongitudeDegrees - (360 * Math.Round((point.LongitudeDegrees - before) / 360));
                chain.Add(new Point(before, point.LatitudeDegrees));
            }

            Look(chain);
            if (chain[0] == chain[^1] && chain.All(_rectangle.Holds))
            {
                _rings.Add(chain[..^1]);
                return;
            }

            List<List<Point>> pieces = Clip(chain, _rectangle);
            if (broken && pieces.Count > 0)
            {
                _broken++;
            }

            _crossing.AddRange(pieces);
        }

        // A line has the land on its left: going north it has the land to its west.
        private void Look(List<Point> chain)
        {
            double x0 = (_rectangle.West + _rectangle.East) / 2, y0 = (_rectangle.South + _rectangle.North) / 2;
            for (int turn = 0; turn < 4; turn++)
            {
                // A quarter turn keeps the sides.
                Point Turned(Point q) => turn switch
                {
                    0 => new(q.X - x0, q.Y - y0),
                    1 => new(q.Y - y0, x0 - q.X),
                    2 => new(x0 - q.X, y0 - q.Y),
                    _ => new(y0 - q.Y, q.X - x0),
                };

                Point a = Turned(chain[0]);
                for (int i = 1; i < chain.Count; i++)
                {
                    Point b = Turned(chain[i]);
                    if ((a.Y > 0) != (b.Y > 0))
                    {
                        double x = a.X - (a.Y / (b.Y - a.Y) * (b.X - a.X));
                        if (x > 0 && x < _nearest[turn])
                        {
                            _nearest[turn] = x;
                            _atSea[turn] = b.Y < a.Y;
                        }
                    }

                    a = b;
                }
            }
        }

        public Sea Finish()
        {
            // A shore is never guessed: where a line ends in the cell, all of it is land.
            if (_broken > 0)
            {
                return new Sea([], _broken);
            }

            Rectangle r = _rectangle;
            var outlines = new List<List<Point>>(Close(_crossing, r));
            outlines.AddRange(_rings.Where(ring => ring.Count >= 3 && Area(ring) < 0));
            List<List<Point>> islands = [.. _rings.Where(ring => ring.Count >= 3 && Area(ring) > 0)];
            int undecided = 0;

            // Without a coast line across it, the rectangle is sea or land as a whole.
            if (_crossing.Count == 0)
            {
                double largest = _rings.Count == 0 ? 0 : Area(_rings.MaxBy(ring => Math.Abs(Area(ring)))!);
                int toward = Array.FindIndex(_nearest, double.IsFinite);
                if (largest > 0 || (largest == 0 && toward >= 0 && _atSea[toward]))
                {
                    outlines.Add(
                        [new(r.West, r.North), new(r.East, r.North), new(r.East, r.South), new(r.West, r.South)]);
                }
                else if (largest == 0 && toward < 0 && _any)
                {
                    undecided = 1;
                }
            }

            // Each island belongs to the smallest sea around it.
            var inside = outlines.Select(_ => new List<List<Point>>()).ToList();
            foreach (List<Point> island in islands)
            {
                int[] around = [.. Enumerable.Range(0, outlines.Count).Where(i => Contains(outlines[i], island[0]))];
                if (around.Length > 0)
                {
                    inside[around.MinBy(i => Math.Abs(Area(outlines[i])))].Add(island);
                }
            }

            return new Sea(
                [.. outlines.Select((outline, i) =>
                    new Part(Degrees(Shared(outline, r)), [.. inside[i].Select(Degrees)]))],
                undecided);
        }
    }

    private static List<Point> Shared(List<Point> ring, Rectangle r)
    {
        var points = new List<Point>(ring.Count);
        for (int i = 0; i < ring.Count; i++)
        {
            Point a = ring[i], b = ring[(i + 1) % ring.Count];
            points.Add(a);
            bool upright = a.X == b.X && (a.X == r.West || a.X == r.East);
            bool level = a.Y == b.Y && (a.Y == r.South || a.Y == r.North);
            if (!upright && !level)
            {
                continue;
            }

            double from = upright ? a.Y : a.X, to = upright ? b.Y : b.X;
            var between = new List<double>();
            for (long k = (long)Math.Floor(Math.Min(from, to) / EdgeStep); k * EdgeStep < Math.Max(from, to); k++)
            {
                if (k * EdgeStep > Math.Min(from, to))
                {
                    between.Add(k * EdgeStep);
                }
            }

            if (to < from)
            {
                between.Reverse();
            }

            points.AddRange(between.Select(at => upright ? new Point(a.X, at) : new Point(at, a.Y)));
        }

        return points;
    }

    private static ImmutableArray<GeoPoint> Degrees(List<Point> ring) =>
        [.. ring.Select(p => new GeoPoint(p.Y, p.X))];

    // Whether an end lies inside the extract, away from its edge. Without a stated box every open end does.
    private static bool Within(GeoPoint p, GeoBounds? extract) => extract is not GeoBounds box
        || (p.LatitudeDegrees > box.SouthDegrees + AtTheEdge && p.LatitudeDegrees < box.NorthDegrees - AtTheEdge
            && (box.EastDegrees >= box.WestDegrees
                ? p.LongitudeDegrees > box.WestDegrees + AtTheEdge && p.LongitudeDegrees < box.EastDegrees - AtTheEdge
                : p.LongitudeDegrees > box.WestDegrees + AtTheEdge || p.LongitudeDegrees < box.EastDegrees - AtTheEdge));

    // The pieces of a chain inside the rectangle; each starts and ends on its edge.
    private static List<List<Point>> Clip(List<Point> chain, Rectangle r)
    {
        var pieces = new List<List<Point>>();
        List<Point>? piece = null;
        for (int i = 1; i < chain.Count; i++)
        {
            Point a = chain[i - 1], b = chain[i];
            double from = 0, to = 1, dx = b.X - a.X, dy = b.Y - a.Y;
            bool Keep(double step, double room)
            {
                if (step == 0)
                {
                    return room >= 0;
                }

                double at = room / step;
                if (step < 0)
                {
                    from = Math.Max(from, at);
                }
                else
                {
                    to = Math.Min(to, at);
                }

                return from < to;
            }

            if (!(Keep(-dx, a.X - r.West) && Keep(dx, r.East - a.X) && Keep(-dy, a.Y - r.South) && Keep(dy, r.North - a.Y)))
            {
                continue;
            }

            // Rounding must not put a point outside.
            Point At(double share) => new(
                Math.Clamp(a.X + (share * dx), r.West, r.East), Math.Clamp(a.Y + (share * dy), r.South, r.North));
            Point enter = from == 0 ? a : At(from);
            Point leave = to == 1 ? b : At(to);
            if (piece is null || piece[^1] != enter)
            {
                piece = [enter];
                pieces.Add(piece);
            }

            piece.Add(leave);
        }

        // A ring that leaves the rectangle may start inside it: its last and first pieces are one.
        if (pieces.Count > 1 && chain[0] == chain[^1] && pieces[0][0] == pieces[^1][^1])
        {
            pieces[^1].AddRange(pieces[0].Skip(1));
            pieces.RemoveAt(0);
        }

        return pieces;
    }

    // The sea lies on the right: from where a coast leaves, clockwise along the edge to where the next one enters.
    private static IEnumerable<List<Point>> Close(List<List<Point>> pieces, Rectangle r)
    {
        double[] starts = [.. pieces.Select(p => r.Along(p[0]))];
        var used = new bool[pieces.Count];
        for (int first = 0; first < pieces.Count; first++)
        {
            if (used[first])
            {
                continue;
            }

            var ring = new List<Point>();
            for (int i = first; !used[i];)
            {
                used[i] = true;
                ring.AddRange(pieces[i]);
                double leave = r.Along(pieces[i][^1]);
                double Ahead(double at) => (at - leave + r.Around) % r.Around;
                int next = Enumerable.Range(0, pieces.Count)
                    .Where(j => !used[j] || j == first)
                    .MinBy(j => Ahead(starts[j]));
                ring.AddRange(r.Corners
                    .Where(c => Ahead(c.At % r.Around) > 0 && Ahead(c.At % r.Around) < Ahead(starts[next]))
                    .OrderBy(c => Ahead(c.At % r.Around))
                    .Select(c => c.Corner));
                i = next;
            }

            if (ring.Count >= 3 && Area(ring) != 0)
            {
                yield return ring;
            }
        }
    }

    // Above 0 for a ring that runs anticlockwise.
    private static double Area(List<Point> ring)
    {
        double twice = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            Point a = ring[i], b = ring[(i + 1) % ring.Count];
            twice += ((a.X - ring[0].X) * (b.Y - ring[0].Y)) - ((b.X - ring[0].X) * (a.Y - ring[0].Y));
        }

        return twice / 2;
    }

    private static bool Contains(List<Point> ring, Point p)
    {
        bool inside = false;
        for (int i = 0; i < ring.Count; i++)
        {
            Point a = ring[i], b = ring[(i + 1) % ring.Count];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < a.X + ((p.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X)))
            {
                inside = !inside;
            }
        }

        return inside;
    }
}
