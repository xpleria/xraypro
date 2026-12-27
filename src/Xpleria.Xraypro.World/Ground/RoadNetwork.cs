using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.World.Ground;

// A point in units of 1e-7 degrees, the grid of OSM. Its order is the identity of a road node.
internal readonly record struct RoadPoint(int Latitude, int Longitude) : IComparable<RoadPoint>
{
    public const double Unit = 1e-7;
    private const int FullTurn = 2_000_000_000;

    public static RoadPoint Of(GeoPoint point) => new(
        (int)Math.Round(point.LatitudeDegrees / Unit),
        (int)Math.Round(RoadPoint.Turned(point.LongitudeDegrees) / Unit));

    // A longitude in -180 up to but not including 180.
    public static double Turned(double longitude) => longitude - (360 * Math.Floor((longitude + 180) / 360));

    public int CompareTo(RoadPoint other) =>
        Latitude != other.Latitude ? Latitude.CompareTo(other.Latitude) : Longitude.CompareTo(other.Longitude);

    // Units of longitude from one point to another, the short way round.
    public static long Across(int from, int to)
    {
        long across = (long)to - from;
        const long turn = 3_600_000_000;
        return across > FullTurn - 200_000_000 ? across - turn : across < -(FullTurn - 200_000_000) ? across + turn : across;
    }
}

// Metres east and north in the surroundings of a home cell. The only functions of the C runtime are here, and
// their result is rounded: everything that follows is the four operations and the square root, which give the
// same bits on every system, so that decisions at a threshold come out the same.
internal readonly record struct RoadPlane(RoadPoint Centre, double EastMetresPerUnit)
{
    public const double NorthMetresPerUnit = 111_320 * RoadPoint.Unit;

    public static RoadPlane At(GeoPoint centre)
    {
        double cosine = Math.Round(Math.Cos(centre.LatitudeDegrees * Math.PI / 180) * 1e6) / 1e6;
        return new RoadPlane(RoadPoint.Of(centre), NorthMetresPerUnit * Math.Max(0.01, cosine));
    }

    public (double East, double North) Offset(RoadPoint from, RoadPoint to) => (
        RoadPoint.Across(from.Longitude, to.Longitude) * EastMetresPerUnit,
        ((long)to.Latitude - from.Latitude) * NorthMetresPerUnit);

    public double Distance(RoadPoint from, RoadPoint to)
    {
        (double east, double north) = Offset(from, to);
        return Math.Sqrt((east * east) + (north * north));
    }
}

// One stretch of road in one direction.
internal readonly record struct RoadEdge(int To, int Milliseconds, bool Tunnel, bool Bridge);

// The roads that vehicles use within the reach around the centre of a home cell.
internal sealed class RoadNetwork
{
    private readonly int[] _first;
    private readonly RoadEdge[] _edges;
    private readonly int[] _firstBack;
    private readonly RoadEdge[] _back;
    private readonly bool[] _open;

    private RoadNetwork(RoadPlane plane, RoadPoint[] nodes, List<(int From, RoadEdge Edge)> edges)
    {
        Plane = plane;
        Nodes = nodes;
        _open = new bool[nodes.Length];
        foreach ((int from, RoadEdge edge) in edges)
        {
            if (!edge.Tunnel)
            {
                _open[from] = _open[edge.To] = true;
            }
        }

        (_first, _edges) = Table(edges, nodes.Length);
        (_firstBack, _back) = Table([.. edges.Select(e => (e.Edge.To, e.Edge with { To = e.From }))], nodes.Length);
    }

    public RoadPlane Plane { get; }

    // Estimated from the arrays: per node its point, its flag and two table starts, per stretch two entries.
    public long Bytes => 200 + (17L * Nodes.Length) + (24L * _edges.Length);

    // In the order of their identities.
    public RoadPoint[] Nodes { get; }

    // Road classes that motor vehicles use, with their speed in m/s (start values of the design: up to 36).
    private static double SpeedOf(string roadClass) => roadClass switch
    {
        "motorway" => 36,
        "trunk" => 28,
        "primary" => 22,
        "secondary" => 19,
        "tertiary" => 17,
        "motorway_link" => 16,
        "trunk_link" => 14,
        "unclassified" => 13,
        "primary_link" or "secondary_link" or "residential" or "road" => 11,
        "tertiary_link" => 9,
        "service" => 6,
        "track" => 5,
        "living_street" => 3,
        _ => 0,
    };

    public static RoadNetwork Build(RoadPlane plane, IEnumerable<MapWay> ways, double reachMetres, CancellationToken ct)
    {
        var stretches = new List<(RoadPoint From, RoadPoint To, int Milliseconds, bool Tunnel, bool Bridge)>();
        foreach (MapWay way in ways.OrderBy(w => w.Id.Value, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            double speed = way.Kind == MapWayKind.Road ? SpeedOf(way.Class) : 0;
            if (speed == 0)
            {
                continue;
            }

            for (int i = 1; i < way.Line.Length; i++)
            {
                RoadPoint a = RoadPoint.Of(way.Line[i - 1]), b = RoadPoint.Of(way.Line[i]);
                if (a == b || plane.Distance(plane.Centre, a) > reachMetres || plane.Distance(plane.Centre, b) > reachMetres)
                {
                    continue;
                }

                int time = Math.Max(1, (int)Math.Round(plane.Distance(a, b) / speed * 1000));
                if (way.Direction != WayDirection.Backward)
                {
                    stretches.Add((a, b, time, way.Tunnel, way.Bridge));
                }

                if (way.Direction != WayDirection.Forward)
                {
                    stretches.Add((b, a, time, way.Tunnel, way.Bridge));
                }
            }
        }

        RoadPoint[] nodes = [.. stretches.SelectMany(s => new[] { s.From, s.To }).Distinct().Order()];
        var index = new Dictionary<RoadPoint, int>(nodes.Length);
        for (int i = 0; i < nodes.Length; i++)
        {
            index[nodes[i]] = i;
        }

        return new RoadNetwork(
            plane, nodes,
            [.. stretches.Select(s => (index[s.From], new RoadEdge(index[s.To], s.Milliseconds, s.Tunnel, s.Bridge)))]);
    }

    // Whether a trip may begin or end here: not inside a tunnel.
    public bool IsOpen(int node) => _open[node];

    // The nodes from which the home point can be reached, and that can be reached from it, within the time.
    public int[] Allowed(int home, long milliseconds, CancellationToken ct)
    {
        long[] there = Search(_first, _edges, home, -1, milliseconds, null, ct);
        long[] back = Search(_firstBack, _back, home, -1, milliseconds, null, ct);
        var allowed = new List<int>();
        for (int node = 0; node < Nodes.Length; node++)
        {
            if (there[node] <= milliseconds && back[node] <= milliseconds && (_open[node] || node == home))
            {
                allowed.Add(node);
            }
        }

        return [.. allowed];
    }

    // The fastest route, as nodes and the stretches between them; null if there is none.
    public (int[] Nodes, RoadEdge[] Edges)? Route(int from, int to, CancellationToken ct)
    {
        var come = new (int Node, int Edge)[Nodes.Length];
        long[] times = Search(_first, _edges, from, to, long.MaxValue - 1, come, ct);
        if (times[to] == long.MaxValue)
        {
            return null;
        }

        var nodes = new List<int> { to };
        var edges = new List<RoadEdge>();
        for (int at = to; at != from; at = come[at].Node)
        {
            edges.Add(_edges[come[at].Edge]);
            nodes.Add(come[at].Node);
        }

        nodes.Reverse();
        edges.Reverse();
        return ([.. nodes], [.. edges]);
    }

    // One stretch leaving or reaching a node, for the heading of a vehicle that does not move.
    public int? Neighbour(int node) => _first[node + 1] > _first[node] ? _edges[_first[node]].To : null;

    // Dijkstra. Equal times are taken in the order of the nodes, so that the same route is found every time.
    private long[] Search(
        int[] first, RoadEdge[] edges, int from, int to, long limit, (int Node, int Edge)[]? come, CancellationToken ct)
    {
        var times = new long[Nodes.Length];
        Array.Fill(times, long.MaxValue);
        times[from] = 0;
        var queue = new PriorityQueue<int, (long Time, int Node)>();
        queue.Enqueue(from, (0, from));
        int taken = 0;
        while (queue.TryDequeue(out int node, out (long Time, int Node) entry))
        {
            if (entry.Time > times[node])
            {
                continue;
            }

            if (node == to)
            {
                break;
            }

            if ((++taken & 1023) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            for (int i = first[node]; i < first[node + 1]; i++)
            {
                RoadEdge edge = edges[i];
                long time = entry.Time + edge.Milliseconds;
                if (time <= limit && time < times[edge.To])
                {
                    times[edge.To] = time;
                    if (come is not null)
                    {
                        come[edge.To] = (node, i);
                    }

                    queue.Enqueue(edge.To, (time, edge.To));
                }
            }
        }

        return times;
    }

    // The stretches of each node in one array, ordered by where they lead.
    private static (int[] First, RoadEdge[] Edges) Table(List<(int From, RoadEdge Edge)> edges, int nodes)
    {
        var first = new int[nodes + 1];
        var table = new RoadEdge[edges.Count];
        int i = 0;
        foreach ((int from, RoadEdge edge) in edges.OrderBy(e => e.From).ThenBy(e => e.Edge.To)
            .ThenBy(e => e.Edge.Milliseconds).ThenBy(e => e.Edge.Tunnel).ThenBy(e => e.Edge.Bridge))
        {
            first[from + 1]++;
            table[i++] = edge;
        }

        for (int node = 0; node < nodes; node++)
        {
            first[node + 1] += first[node];
        }

        return (first, table);
    }
}
