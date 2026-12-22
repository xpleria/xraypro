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

    // Broken counts the coast lines left out because they end inside the extract: a shore is never guessed.
    internal sealed record Sea(ImmutableArray<Part> Parts, int Broken);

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

    public static Sea Build(IReadOnlyList<ImmutableArray<GeoPoint>> coasts, GeoBounds cell, GeoBounds? extract)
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

        if (south >= north || west >= east)
        {
            return new Sea([], 0);
        }

        var rectangle = new Rectangle(west, south, east, north);
        (List<List<Point>> chains, int broken) = Chains(coasts, (west + east) / 2, extract);

        var crossing = new List<List<Point>>();
        var rings = new List<List<Point>>();
        foreach (List<Point> chain in chains)
        {
            if (chain[0] == chain[^1] && chain.All(rectangle.Holds))
            {
                rings.Add(chain[..^1]);
            }
            else
            {
                crossing.AddRange(Clip(chain, rectangle));
            }
        }

        var outlines = new List<List<Point>>(Close(crossing, rectangle));
        outlines.AddRange(rings.Where(r => r.Count >= 3 && Area(r) < 0));
        List<List<Point>> islands = [.. rings.Where(r => r.Count >= 3 && Area(r) > 0)];

        // Without a coast line across it, the rectangle is sea or land as a whole.
        if (crossing.Count == 0)
        {
            double largest = rings.Count == 0 ? 0 : Area(rings.MaxBy(r => Math.Abs(Area(r)))!);
            bool sea = largest > 0
                || (largest == 0 && IsSea(new Point((west + east) / 2, (south + north) / 2), chains));
            if (sea)
            {
                outlines.Add([new(west, north), new(east, north), new(east, south), new(west, south)]);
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
            [.. outlines.Select((outline, i) => new Part(Degrees(outline), [.. inside[i].Select(Degrees)]))],
            broken);
    }

    private static ImmutableArray<GeoPoint> Degrees(List<Point> ring) =>
        [.. ring.Select(p => new GeoPoint(p.Y, p.X))];

    // The lines joined end to start, in longitudes near the middle of the rectangle.
    private static (List<List<Point>> Chains, int Broken) Chains(
        IReadOnlyList<ImmutableArray<GeoPoint>> coasts, double middle, GeoBounds? extract)
    {
        var starting = new Dictionary<GeoPoint, int>();
        var ended = new HashSet<GeoPoint>();
        for (int i = 0; i < coasts.Count; i++)
        {
            if (coasts[i].Length >= 2)
            {
                starting.TryAdd(coasts[i][0], i);
                ended.Add(coasts[i][^1]);
            }
        }

        var used = new bool[coasts.Count];
        var chains = new List<List<Point>>();
        int broken = 0;

        void Follow(int first)
        {
            var points = new List<GeoPoint> { coasts[first][0] };
            for (int i = first; !used[i];)
            {
                used[i] = true;
                points.AddRange(coasts[i].Skip(1));
                if (!starting.TryGetValue(coasts[i][^1], out i))
                {
                    break;
                }
            }

            bool closed = points[0] == points[^1];
            if (!closed && (Within(points[0], extract) || Within(points[^1], extract)))
            {
                broken++;
                return;
            }

            var chain = new List<Point>(points.Count);
            double before = middle;
            foreach (GeoPoint point in points)
            {
                before = point.LongitudeDegrees - (360 * Math.Round((point.LongitudeDegrees - before) / 360));
                chain.Add(new Point(before, point.LatitudeDegrees));
            }

            chains.Add(chain);
        }

        // Lines that nothing leads into come first; what is then left are rings.
        for (int i = 0; i < coasts.Count; i++)
        {
            if (coasts[i].Length >= 2 && !used[i] && !ended.Contains(coasts[i][0]))
            {
                Follow(i);
            }
        }

        for (int i = 0; i < coasts.Count; i++)
        {
            if (coasts[i].Length >= 2 && !used[i])
            {
                Follow(i);
            }
        }

        return (chains, broken);
    }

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

    // The first coast east of a point says on which side the point is: going north it has the land to its west.
    // Without a coast to the east the other directions are looked at; without any coast the place is land.
    private static bool IsSea(Point p, List<List<Point>> chains)
    {
        for (int turn = 0; turn < 4; turn++)
        {
            // A quarter turn keeps the sides.
            Point Turned(Point q) => turn switch
            {
                0 => new(q.X - p.X, q.Y - p.Y),
                1 => new(q.Y - p.Y, p.X - q.X),
                2 => new(p.X - q.X, p.Y - q.Y),
                _ => new(p.Y - q.Y, q.X - p.X),
            };

            double nearest = double.PositiveInfinity;
            bool sea = false;
            foreach (List<Point> chain in chains)
            {
                for (int i = 1; i < chain.Count; i++)
                {
                    Point a = Turned(chain[i - 1]), b = Turned(chain[i]);
                    if ((a.Y > 0) == (b.Y > 0))
                    {
                        continue;
                    }

                    double x = a.X - (a.Y / (b.Y - a.Y) * (b.X - a.X));
                    if (x > 0 && x < nearest)
                    {
                        nearest = x;
                        sea = b.Y < a.Y;
                    }
                }
            }

            if (nearest < double.PositiveInfinity)
            {
                return sea;
            }
        }

        return false;
    }
}
