using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.World.Ground;

namespace Xpleria.Xraypro.World.Maritime;

// A place in metres east and north of the centre of a home cell.
internal readonly record struct Place(double East, double North)
{
    public static Place operator +(Place a, Place b) => new(a.East + b.East, a.North + b.North);

    public static Place operator -(Place a, Place b) => new(a.East - b.East, a.North - b.North);

    public static Place operator *(Place a, double f) => new(a.East * f, a.North * f);

    public double Length => Math.Sqrt((East * East) + (North * North));

    public static double Dot(Place a, Place b) => (a.East * b.East) + (a.North * b.North);

    public static double Cross(Place a, Place b) => (a.East * b.North) - (a.North * b.East);
}

// The water within the reach around the centre of a home cell: a grid of places a vessel can be at, and the
// shore. A vessel keeps a clearance to the shore, so whatever keeps it and starts on water stays on water. Only
// the four operations and the square root decide here, so that every system decides the same.
internal sealed class WaterNetwork
{
    public const double Spacing = 50;
    public const double Clearance = 25;

    private const double Bucket = 100;
    private const double ShorePiece = 25;

    // The eight neighbours, as columns and rows.
    private static readonly (int Column, int Row)[] Steps =
        [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)];

    private readonly double _reach;
    private readonly Dictionary<(int, int), List<(Place A, Place B)>> _shore = [];
    private readonly bool[] _open;
    private readonly byte[] _links;
    private long _pieces;
    private bool _noShore;

    private WaterNetwork(RoadPlane plane, double reach)
    {
        Plane = plane;
        _reach = reach;
        Side = (int)(2 * reach / Spacing) + 1;
        _open = new bool[Side * Side];
        _links = new byte[Side * Side];
    }

    public RoadPlane Plane { get; }

    public int Side { get; }

    public int Nodes => _open.Length;

    public long Bytes => 1_000 + (2L * Nodes) + (48 * _pieces);

    public bool IsOpen(int node) => _open[node];

    public Place At(int node) => new(-_reach + (node % Side * Spacing), -_reach + (node / Side * Spacing));

    public static WaterNetwork Build(RoadPlane plane, IEnumerable<WaterBody> water, double reach, CancellationToken ct,
        bool testWithoutShore = false)
    {
        var network = new WaterNetwork(plane, reach);
        Body[] bodies = [.. water.Select(body => new Body(body, plane))];
        var wet = new bool[network.Nodes];
        foreach (Body body in bodies)
        {
            ct.ThrowIfCancellationRequested();
            network.Fill(body, wet);
        }

        foreach (Body body in bodies)
        {
            foreach ((Place a, Place b) in body.Edges)
            {
                ct.ThrowIfCancellationRequested();
                network.AddShore(a, b, bodies);
            }
        }

        // With no shore in reach every place is clear of it; a test can ask for the long way to compare.
        network._noShore = network._shore.Count == 0 && !testWithoutShore;
        for (int node = 0; node < wet.Length; node++)
        {
            Place at = network.At(node);
            network._open[node] = wet[node] && at.Length <= reach && network.Clear(at, at, Clearance);
        }

        for (int node = 0; node < wet.Length; node++)
        {
            if (node % network.Side == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            // Each pair once: the first four directions and their opposites.
            for (int d = 0; d < 4; d++)
            {
                int other = network.Step(node, d);
                if (network._open[node] && other >= 0 && network._open[other]
                    && network.Clear(network.At(node), network.At(other), Clearance))
                {
                    network._links[node] |= (byte)(1 << d);
                    network._links[other] |= (byte)(1 << (d + 4));
                }
            }
        }

        return network;
    }

    // Whether no shore comes nearer to the line than the distance.
    public bool Clear(Place from, Place to, double distance)
    {
        if (_noShore)
        {
            return true;
        }

        int parts = Math.Max(1, (int)Math.Ceiling((to - from).Length / Bucket));
        Place step = (to - from) * (1.0 / parts);
        for (int i = 0; i < parts; i++)
        {
            Place a = from + (step * i), b = i == parts - 1 ? to : from + (step * (i + 1));
            for (int x = Cell(Math.Min(a.East, b.East) - distance); x <= Cell(Math.Max(a.East, b.East) + distance); x++)
            {
                for (int y = Cell(Math.Min(a.North, b.North) - distance); y <= Cell(Math.Max(a.North, b.North) + distance); y++)
                {
                    if (_shore.TryGetValue((x, y), out List<(Place A, Place B)>? pieces)
                        && pieces.Any(piece => Distance(a, b, piece.A, piece.B) < distance))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    // Whether another network has the same open places and links.
    public bool SameAs(WaterNetwork other) =>
        _open.AsSpan().SequenceEqual(other._open) && _links.AsSpan().SequenceEqual(other._links);

    // Every node within so many metres of water way from a node, in the order of the nodes.
    public int[] Reachable(int from, double metres, CancellationToken ct)
    {
        var best = new Dictionary<int, double> { [from] = 0 };
        var next = new PriorityQueue<int, (double, int)>();
        next.Enqueue(from, (0, from));
        var done = new List<int>();
        while (next.TryDequeue(out int node, out (double Metres, int) priority))
        {
            if (priority.Metres > best[node])
            {
                continue;
            }

            if ((done.Count & 4095) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            done.Add(node);
            for (int d = 0; d < 8; d++)
            {
                if ((_links[node] & (1 << d)) == 0)
                {
                    continue;
                }

                int other = Step(node, d);
                double through = priority.Metres + StepMetres(d);
                if (through <= metres && (!best.TryGetValue(other, out double known) || through < known))
                {
                    best[other] = through;
                    next.Enqueue(other, (through, other));
                }
            }
        }

        done.Sort();
        return [.. done];
    }

    // The shortest way over the grid from one node to another, or null if the water does not connect them.
    public List<Place>? Route(int from, int to, CancellationToken ct)
    {
        Place goal = At(to);
        var best = new Dictionary<int, (double Metres, int Before)> { [from] = (0, -1) };
        var next = new PriorityQueue<(int Node, double Metres), (double, int)>();
        next.Enqueue((from, 0), ((goal - At(from)).Length, from));
        int seen = 0;
        while (next.TryDequeue(out (int Node, double Metres) entry, out _))
        {
            (int node, double metres) = entry;
            if (node == to)
            {
                var way = new List<Place>();
                for (int at = to; at >= 0; at = best[at].Before)
                {
                    way.Add(At(at));
                }

                way.Reverse();
                return way;
            }

            if (metres > best[node].Metres)
            {
                continue;
            }

            if ((seen++ & 4095) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            for (int d = 0; d < 8; d++)
            {
                if ((_links[node] & (1 << d)) == 0)
                {
                    continue;
                }

                int other = Step(node, d);
                double through = metres + StepMetres(d);
                if (!best.TryGetValue(other, out (double Metres, int Before) known) || through < known.Metres)
                {
                    best[other] = (through, node);
                    next.Enqueue((other, through), (through + (goal - At(other)).Length, other));
                }
            }
        }

        return null;
    }

    private static double StepMetres(int direction) => direction % 2 == 0 ? Spacing : Spacing * Math.Sqrt(2);

    private int Step(int node, int direction)
    {
        int column = (node % Side) + Steps[direction].Column, row = (node / Side) + Steps[direction].Row;
        return column >= 0 && column < Side && row >= 0 && row < Side ? (row * Side) + column : -1;
    }

    // The nodes inside a body: row by row between the crossings of its rings.
    private void Fill(Body body, bool[] wet)
    {
        var crossings = new Dictionary<int, List<double>>();
        foreach ((Place a, Place b) in body.Edges)
        {
            double low = Math.Min(a.North, b.North), high = Math.Max(a.North, b.North);
            int first = Math.Max(0, (int)Math.Ceiling((low + _reach) / Spacing));
            for (int row = first; row < Side && -_reach + (row * Spacing) < high; row++)
            {
                double north = -_reach + (row * Spacing);
                if (north < low)
                {
                    continue;
                }

                if (!crossings.TryGetValue(row, out List<double>? easts))
                {
                    crossings[row] = easts = [];
                }

                easts.Add(a.East + ((north - a.North) / (b.North - a.North) * (b.East - a.East)));
            }
        }

        foreach ((int row, List<double> easts) in crossings)
        {
            easts.Sort();
            for (int i = 0; i + 1 < easts.Count; i += 2)
            {
                int first = Math.Max(0, (int)Math.Ceiling((easts[i] + _reach) / Spacing));
                for (int column = first; column < Side && -_reach + (column * Spacing) < easts[i + 1]; column++)
                {
                    wet[(row * Side) + column] = true;
                }
            }
        }
    }

    // An edge of a ring is shore except where water lies on both sides, as between two cells of the sea.
    private void AddShore(Place a, Place b, Body[] bodies)
    {
        double limit = _reach + Bucket;
        if (Math.Min(a.East, b.East) > limit || Math.Max(a.East, b.East) < -limit
            || Math.Min(a.North, b.North) > limit || Math.Max(a.North, b.North) < -limit)
        {
            return;
        }

        double length = (b - a).Length;
        if (length == 0)
        {
            return;
        }

        int parts = (int)Math.Ceiling(length / ShorePiece);
        Place step = (b - a) * (1.0 / parts), aside = new Place(-(b - a).North, (b - a).East) * (0.5 / length);
        for (int i = 0; i < parts; i++)
        {
            Place from = a + (step * i), to = a + (step * (i + 1)), middle = a + (step * (i + 0.5));
            if (Math.Abs(middle.East) > limit || Math.Abs(middle.North) > limit
                || (Array.Exists(bodies, body => body.Holds(middle + aside))
                    && Array.Exists(bodies, body => body.Holds(middle - aside))))
            {
                continue;
            }

            _pieces++;
            var key = (Cell(middle.East), Cell(middle.North));
            var keys = new HashSet<(int, int)>
            {
                key, (Cell(from.East), Cell(from.North)), (Cell(to.East), Cell(to.North)),
            };
            foreach ((int, int) cell in keys)
            {
                if (!_shore.TryGetValue(cell, out List<(Place A, Place B)>? pieces))
                {
                    _shore[cell] = pieces = [];
                }

                pieces.Add((from, to));
            }
        }
    }

    private static int Cell(double metres) => (int)Math.Floor(metres / Bucket);

    private static double Distance(Place a, Place b, Place c, Place d)
    {
        if (Place.Cross(b - a, c - a) * Place.Cross(b - a, d - a) < 0
            && Place.Cross(d - c, a - c) * Place.Cross(d - c, b - c) < 0)
        {
            return 0;
        }

        return Math.Min(Math.Min(ToLine(a, c, d), ToLine(b, c, d)), Math.Min(ToLine(c, a, b), ToLine(d, a, b)));
    }

    private static double ToLine(Place point, Place a, Place b)
    {
        Place along = b - a;
        double square = Place.Dot(along, along);
        double share = square == 0 ? 0 : Math.Clamp(Place.Dot(point - a, along) / square, 0, 1);
        return (point - (a + (along * share))).Length;
    }

    // A water area in the plane of the cell, with its edges by the band of latitude they cross.
    private sealed class Body
    {
        private readonly Dictionary<int, List<(Place A, Place B)>> _bands = [];
        private readonly double _west = double.MaxValue, _east = double.MinValue;
        private readonly double _south = double.MaxValue, _north = double.MinValue;

        public Body(WaterBody water, RoadPlane plane)
        {
            foreach (IReadOnlyList<GeoPoint> ring in water.Islands.Prepend(water.Outline))
            {
                Place[] places =
                [
                    .. ring.Select(point =>
                    {
                        (double east, double north) = plane.Offset(plane.Centre, RoadPoint.Of(point));
                        return new Place(east, north);
                    }),
                ];
                for (int i = 0; i < places.Length; i++)
                {
                    Edges.Add((places[i], places[(i + 1) % places.Length]));
                    _west = Math.Min(_west, places[i].East);
                    _east = Math.Max(_east, places[i].East);
                    _south = Math.Min(_south, places[i].North);
                    _north = Math.Max(_north, places[i].North);
                }
            }

            foreach ((Place a, Place b) in Edges)
            {
                // Only the bands near the cell are ever asked about.
                int first = Math.Max(-1_000, Cell(Math.Min(a.North, b.North)));
                int last = Math.Min(1_000, Cell(Math.Max(a.North, b.North)));
                for (int band = first; band <= last; band++)
                {
                    if (!_bands.TryGetValue(band, out List<(Place A, Place B)>? edges))
                    {
                        _bands[band] = edges = [];
                    }

                    edges.Add((a, b));
                }
            }
        }

        public List<(Place A, Place B)> Edges { get; } = [];

        public bool Holds(Place point)
        {
            if (point.East < _west || point.East > _east || point.North < _south || point.North > _north
                || !_bands.TryGetValue(Cell(point.North), out List<(Place A, Place B)>? edges))
            {
                return false;
            }

            bool inside = false;
            foreach ((Place a, Place b) in edges)
            {
                if (a.North > point.North != b.North > point.North
                    && point.East < a.East + ((point.North - a.North) / (b.North - a.North) * (b.East - a.East)))
                {
                    inside = !inside;
                }
            }

            return inside;
        }
    }
}
