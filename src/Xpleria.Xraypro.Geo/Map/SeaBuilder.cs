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

    /// <summary>The side of a sea cell in degrees.</summary>
    public const double Side = 0.25;

    // Columns of cells around the Earth.
    private const int Around = 1440;

    internal enum CellState : byte
    {
        Land,
        Sea,
        Unsettled,
        Coast,
    }

    // Rows and columns count cells from latitude and longitude 0; columns come round at 180. Outside is land.
    internal sealed record Grid(int South, int West, int Rows, int Columns, CellState[] States)
    {
        public CellState At(int row, int column) =>
            IndexOf(row, column) is int index and >= 0 ? States[index] : CellState.Land;

        public int IndexOf(int row, int column)
        {
            int up = row - South, across = (((column - West) % Around) + Around) % Around;
            return up >= 0 && up < Rows && across < Columns ? (up * Columns) + across : -1;
        }

        public GeoBounds Bounds(int index)
        {
            int column = West + (index % Columns);
            column = column >= Around / 2 ? column - Around : column;
            double south = (South + (index / Columns)) * Side, west = column * Side;
            return new GeoBounds(south, west, south + Side, west + Side);
        }
    }

    public static Sea Build(IEnumerable<ImmutableArray<GeoPoint>> ways, GeoBounds cell, GeoBounds? extract) =>
        Build(() => Join(ways), [cell], extract)[0];

    // Cells with a coast across them are settled by it. The others take the state of the shared edges of their
    // neighbours, in rounds, each decided from the rounds before; where two differ the cell is left open. What no
    // settled cell reaches goes by the side of the nearest coast.
    public static Grid Settle(Func<IEnumerable<ImmutableArray<GeoPoint>>> chains, GeoBounds? extract)
    {
        Grid grid = Empty(chains, extract);
        int count = grid.States.Length;
        var cells = new Cell?[count];
        var any = false;
        foreach (ImmutableArray<GeoPoint> line in chains())
        {
            any = true;
            var chain = Chain.Of(line, extract);
            var met = new HashSet<int>();
            foreach (Extent e in chain.Runs)
            {
                for (int row = (int)Math.Floor(e.South / Side); row <= (int)Math.Floor(e.North / Side); row++)
                {
                    for (int column = (int)Math.Floor(e.West / Side); column <= (int)Math.Floor(e.East / Side); column++)
                    {
                        if (grid.IndexOf(row, column) is int index and >= 0)
                        {
                            met.Add(index);
                        }
                    }
                }
            }

            foreach (int index in met)
            {
                (cells[index] ??= Cell.Of(grid.Bounds(index), extract))?.Add(chain);
            }
        }

        if (!any)
        {
            return grid;
        }

        var known = new CellState?[count];
        var edges = new bool[count][];
        var settled = new List<int>();
        for (int i = 0; i < count; i++)
        {
            known[i] = cells[i]?.Own;
            if (known[i] == CellState.Coast)
            {
                edges[i] = cells[i]!.Edges();
                settled.Add(i);
            }

            cells[i] = null;
        }

        // What a cell says to its neighbour across edge `side`; null where it says nothing.
        bool? Says(int index, int side) => known[index] switch
        {
            CellState.Coast => edges[index][side],
            CellState.Land => false,
            CellState.Sea => true,
            _ => null,
        };

        int Beside(int index, int side)
        {
            int row = grid.South + (index / grid.Columns), column = grid.West + (index % grid.Columns);
            return grid.IndexOf(
                row + (side == 0 ? 1 : side == 2 ? -1 : 0), column + (side == 1 ? 1 : side == 3 ? -1 : 0));
        }

        while (settled.Count > 0)
        {
            var next = new SortedSet<int>(
                settled.SelectMany(i => Enumerable.Range(0, 4).Select(side => Beside(i, side)))
                    .Where(i => i >= 0 && known[i] is null));
            var round = new List<(int Index, CellState State)>(next.Count);
            foreach (int i in next)
            {
                bool sea = false, land = false;
                for (int side = 0; side < 4; side++)
                {
                    if (Beside(i, side) is int other and >= 0 && Says(other, (side + 2) % 4) is bool said)
                    {
                        sea |= said;
                        land |= !said;
                    }
                }

                if (sea || land)
                {
                    round.Add((i, sea && land ? CellState.Unsettled : sea ? CellState.Sea : CellState.Land));
                }
            }

            foreach ((int index, CellState state) in round)
            {
                known[index] = state;
            }

            settled = [.. round.Where(r => r.State != CellState.Unsettled).Select(r => r.Index)];
        }

        Nearest(chains, extract, grid, known);
        for (int i = 0; i < count; i++)
        {
            grid.States[i] = known[i] ?? CellState.Land;
        }

        return grid;
    }

    // The grid over the box of the extract; without one, over the coast lines and one cell around them.
    private static Grid Empty(Func<IEnumerable<ImmutableArray<GeoPoint>>> chains, GeoBounds? extract)
    {
        double south = 90, west = double.MaxValue, north = -90, east = double.MinValue;
        int around = 0;
        if (extract is GeoBounds box)
        {
            (south, west, north, east) = (box.SouthDegrees, box.WestDegrees, box.NorthDegrees, box.EastDegrees);
            east += east < west ? 360 : 0;
        }
        else
        {
            around = 1;
            foreach (ImmutableArray<GeoPoint> line in chains())
            {
                Extent all = Chain.Of(line, null).All;
                (south, west) = (Math.Min(south, all.South), Math.Min(west, all.West));
                (north, east) = (Math.Max(north, all.North), Math.Max(east, all.East));
            }

            if (north < south)
            {
                return new Grid(0, 0, 0, 0, []);
            }
        }

        int bottom = Math.Max((int)(-90 / Side), (int)Math.Floor(south / Side) - around);
        int top = Math.Min((int)(90 / Side), (int)Math.Ceiling(north / Side) + around);
        int left = (int)Math.Floor(west / Side) - around;
        int columns = Math.Min(Around, (int)Math.Ceiling(east / Side) + around - left);
        int rows = Math.Max(0, top - bottom);
        return new Grid(bottom, left, rows, columns, new CellState[rows * columns]);
    }

    // For the cells that nothing reached: the side of the nearest coast, unless the coast is lost there.
    private static void Nearest(
        Func<IEnumerable<ImmutableArray<GeoPoint>>> chains, GeoBounds? extract, Grid grid, CellState?[] known)
    {
        var open = new List<(int Index, Point Middle, double East)>();
        for (int i = 0; i < known.Length; i++)
        {
            if (known[i] is null && Cell.Of(grid.Bounds(i), extract) is Cell cell)
            {
                Rectangle r = cell.Bounds;
                double y = (r.South + r.North) / 2;
                open.Add((i, new Point((r.West + r.East) / 2, y), Math.Cos(y * Math.PI / 180)));
            }
        }

        if (open.Count == 0)
        {
            return;
        }

        double[] best = [.. Enumerable.Repeat(double.PositiveInfinity, open.Count)];
        var found = new CellState[open.Count];
        foreach (ImmutableArray<GeoPoint> line in chains())
        {
            var chain = Chain.Of(line, extract);
            for (int k = 0; k < open.Count; k++)
            {
                (_, Point m, double east) = open[k];
                double turn = 360 * Math.Round((m.X - ((chain.All.West + chain.All.East) / 2)) / 360);

                // From the middle of the cell, in degrees of latitude.
                Point From(Point p) => new((p.X + turn - m.X) * east, p.Y - m.Y);

                for (int run = 0; run < chain.Runs.Length; run++)
                {
                    Extent e = chain.Runs[run];
                    Point low = From(new Point(e.West, e.South)), high = From(new Point(e.East, e.North));
                    double dx = Math.Max(0, Math.Max(low.X, -high.X)), dy = Math.Max(0, Math.Max(low.Y, -high.Y));
                    if ((dx * dx) + (dy * dy) >= best[k])
                    {
                        continue;
                    }

                    int last = Math.Min(chain.Points.Length - 1, (run + 1) * Chain.Run);
                    for (int i = (run * Chain.Run) + 1; i <= last; i++)
                    {
                        Point a = From(chain.Points[i - 1]), b = From(chain.Points[i]);
                        double x = b.X - a.X, y = b.Y - a.Y, length = (x * x) + (y * y);
                        double at = length == 0 ? 0 : Math.Clamp(-((a.X * x) + (a.Y * y)) / length, 0, 1);
                        double px = a.X + (at * x), py = a.Y + (at * y), far = (px * px) + (py * py);
                        if (far < best[k])
                        {
                            best[k] = far;
                            found[k] = SideOf(chain, i, at, From);
                        }
                    }
                }
            }
        }

        for (int k = 0; k < open.Count; k++)
        {
            if (double.IsFinite(best[k]))
            {
                known[open[k].Index] = found[k];
            }
        }
    }

    // The side of the point 0, 0, whose nearest point of the chain is at share `at` of the segment ending at i.
    private static CellState SideOf(Chain chain, int i, double at, Func<Point, Point> from)
    {
        static double Cross(Point a, Point b) => (a.X * b.Y) - (a.Y * b.X);
        static Point Step(Point a, Point b) => new(b.X - a.X, b.Y - a.Y);

        Point[] points = chain.Points;
        Point first = from(points[i - 1]), second = from(points[i]);

        // The sea lies on the right, so a point to the right of the way along is at sea.
        CellState Along() => Cross(Step(first, second), new Point(-first.X, -first.Y)) < 0
            ? CellState.Sea : CellState.Land;

        if (at is > 0 and < 1)
        {
            return Along();
        }

        int v = at <= 0 ? i - 1 : i;
        bool ring = points[0] == points[^1];
        if (!ring && (v == 0 || v == points.Length - 1))
        {
            return chain.Loose.Contains(points[v]) ? CellState.Unsettled : Along();
        }

        // Nearest to a corner: the point is on its outer side, which a turn to the left has on the right.
        Point u = from(points[v == 0 ? points.Length - 2 : v - 1]), here = from(points[v]);
        Point w = from(points[v == points.Length - 1 ? 1 : v + 1]);
        double turned = Cross(Step(u, here), Step(here, w));
        return turned > 0 ? CellState.Sea : turned < 0 ? CellState.Land : Along();
    }

    // The chains are read once, however many cells are asked for.
    public static Sea[] Build(
        Func<IEnumerable<ImmutableArray<GeoPoint>>> chains, IReadOnlyList<GeoBounds> cells, GeoBounds? extract)
    {
        Cell?[] work = [.. cells.Select(c => Cell.Of(c, extract))];
        foreach (ImmutableArray<GeoPoint> line in chains())
        {
            var chain = Chain.Of(line, extract);
            foreach (Cell? cell in work)
            {
                cell?.Add(chain);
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

    private readonly record struct Extent(double West, double South, double East, double North)
    {
        public bool Meets(Rectangle r) => West <= r.East && East >= r.West && South <= r.North && North >= r.South;
    }

    // A chain in longitudes that run on across 180, with the extent of each run of its points, so that a cell
    // looks only at the runs that can matter to it, and with the ends where the extract has lost the rest.
    private sealed record Chain(Point[] Points, Extent[] Runs, Extent All, Point[] Loose)
    {
        public const int Run = 64;

        public static Chain Of(ImmutableArray<GeoPoint> line, GeoBounds? extract)
        {
            var points = new Point[line.Length];
            double before = line[0].LongitudeDegrees;
            for (int i = 0; i < points.Length; i++)
            {
                double x = line[i].LongitudeDegrees;
                before = x - (360 * Math.Round((x - before) / 360));
                points[i] = new Point(before, line[i].LatitudeDegrees);
            }

            Point[] loose = line[0] == line[^1] ? []
                : [.. new[] { (line[0], points[0]), (line[^1], points[^1]) }
                    .Where(end => Within(end.Item1, extract)).Select(end => end.Item2)];
            return With(points, loose);
        }

        public Chain Shifted(double degrees) => degrees == 0 ? this : With(
            [.. Points.Select(p => new Point(p.X + degrees, p.Y))],
            [.. Loose.Select(p => new Point(p.X + degrees, p.Y))]);

        private static Chain With(Point[] points, Point[] loose)
        {
            var runs = new Extent[(points.Length + Run - 2) / Run];
            for (int run = 0; run < runs.Length; run++)
            {
                Point first = points[run * Run];
                double west = first.X, south = first.Y, east = first.X, north = first.Y;
                for (int i = (run * Run) + 1; i <= Math.Min(points.Length - 1, (run + 1) * Run); i++)
                {
                    west = Math.Min(west, points[i].X);
                    south = Math.Min(south, points[i].Y);
                    east = Math.Max(east, points[i].X);
                    north = Math.Max(north, points[i].Y);
                }

                runs[run] = new Extent(west, south, east, north);
            }

            var all = new Extent(
                runs.Min(r => r.West), runs.Min(r => r.South), runs.Max(r => r.East), runs.Max(r => r.North));
            return new Chain(points, runs, all, loose);
        }
    }

    // What one rectangle has gathered from the chains.
    private sealed class Cell
    {
        private readonly Rectangle _rectangle;
        private readonly List<List<Point>> _crossing = [];
        private readonly List<List<Point>> _rings = [];

        private int _broken;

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

        public void Add(Chain given)
        {
            double middle = (_rectangle.West + _rectangle.East) / 2;
            Chain chain = given.Shifted(360 * Math.Round((middle - ((given.All.West + given.All.East) / 2)) / 360));
            // Only the cell that holds a loose end cannot be settled; elsewhere the line goes from edge to edge.
            _broken += chain.Loose.Count(_rectangle.Holds);
            if (!chain.All.Meets(_rectangle))
            {
                return;
            }

            Point[] points = chain.Points;
            if (points[0] == points[^1] && _rectangle.Holds(new Point(chain.All.West, chain.All.South))
                && _rectangle.Holds(new Point(chain.All.East, chain.All.North)))
            {
                _rings.Add([.. points[..^1]]);
                return;
            }

            _crossing.AddRange(Clip(chain, _rectangle));
        }

        // What the cell holds by itself; null where it needs its neighbours.
        public CellState? Own => _broken > 0 ? CellState.Unsettled
            : _crossing.Count > 0 || _rings.Count > 0 ? CellState.Coast : null;

        public Rectangle Bounds => _rectangle;

        private (List<List<Point>> Outlines, List<List<Point>>[] Islands) Shapes()
        {
            Rectangle r = _rectangle;
            var outlines = new List<List<Point>>(Close(_crossing, r));
            outlines.AddRange(_rings.Where(ring => ring.Count >= 3 && Area(ring) < 0));
            List<List<Point>> islands = [.. _rings.Where(ring => ring.Count >= 3 && Area(ring) > 0)];

            // Around rings alone the sea or the land is what the largest of them does not hold.
            if (_crossing.Count == 0 && _rings.Count > 0 && Area(_rings.MaxBy(ring => Math.Abs(Area(ring)))!) > 0)
            {
                outlines.Add(Corners(r));
            }

            // Each island belongs to the smallest sea around it.
            List<List<Point>>[] inside = [.. outlines.Select(_ => new List<List<Point>>())];
            foreach (List<Point> island in islands)
            {
                int[] around = [.. Enumerable.Range(0, outlines.Count).Where(i => Contains(outlines[i], island[0]))];
                if (around.Length > 0)
                {
                    inside[around.MinBy(i => Math.Abs(Area(outlines[i])))].Add(island);
                }
            }

            return (outlines, inside);
        }

        // Whether the middle of each edge is at sea, in the order north, east, south, west. No coast crosses an
        // edge that the cell beyond it has no coast on, so the middle speaks for the whole edge.
        public bool[] Edges()
        {
            (List<List<Point>> outlines, List<List<Point>>[] islands) = Shapes();
            Rectangle r = _rectangle;
            double x = (r.West + r.East) / 2, y = (r.South + r.North) / 2;
            const double In = 1e-9;
            Point[] places = [new(x, r.North - In), new(r.East - In, y), new(x, r.South + In), new(r.West + In, y)];
            return
            [
                .. places.Select(p => Enumerable.Range(0, outlines.Count)
                    .Any(i => Contains(outlines[i], p) && !islands[i].Any(island => Contains(island, p)))),
            ];
        }

        public Sea Finish()
        {
            // A shore is never guessed: where a line ends in the cell, all of it is land.
            if (_broken > 0)
            {
                return new Sea([], 1);
            }

            (List<List<Point>> outlines, List<List<Point>>[] islands) = Shapes();
            return new Sea(
                [.. outlines.Select((outline, i) =>
                    new Part(Degrees(Shared(outline, _rectangle)), [.. islands[i].Select(Degrees)]))],
                0);
        }
    }

    private static List<Point> Corners(Rectangle r) =>
        [new(r.West, r.North), new(r.East, r.North), new(r.East, r.South), new(r.West, r.South)];

    // A cell that is sea as a whole.
    public static Sea Open(GeoBounds cell, GeoBounds? extract) => Cell.Of(cell, extract) is Cell found
        ? new Sea([new Part(Degrees(Shared(Corners(found.Bounds), found.Bounds)), [])], 0)
        : new Sea([], 0);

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
    private static List<List<Point>> Clip(Chain whole, Rectangle r)
    {
        Point[] chain = whole.Points;
        var pieces = new List<List<Point>>();
        List<Point>? piece = null;
        for (int i = 1; i < chain.Length; i++)
        {
            // A run of points away from the rectangle has nothing in it.
            if ((i - 1) % Chain.Run == 0 && !whole.Runs[(i - 1) / Chain.Run].Meets(r))
            {
                i += Chain.Run - 1;
                continue;
            }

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

            // A crossing lies exactly on the edge: rounding must not leave it a hair inside or outside.
            static double Snap(double v, double low, double high) =>
                v - low < 1e-9 ? low : high - v < 1e-9 ? high : v;
            Point At(double share) => new(
                Snap(a.X + (share * dx), r.West, r.East), Snap(a.Y + (share * dy), r.South, r.North));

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
