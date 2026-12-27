using System.Collections.Concurrent;
using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.World.Ground;

// The vehicles of a world. Each cell of the Earth is the home of some; what a vehicle does in a period follows
// from seed, cell and period number alone. The caches only save work: losing them changes nothing.
internal sealed class GroundTargets
{
    private const string Purpose = "ground targets";
    private const double ReachedShare = 0.4;
    private const double RampSeconds = 20;
    private const double MetresPerDegree = 111_320;

    // Fixed numbers, not the number of processors: with them and the cache's limit the memory has a bound.
    private const int CellsAtOnce = 4;
    internal const int MapRequestsAtOnce = 2;

    private readonly WorldOptions _options;
    private readonly IMapSource _map;
    private readonly PhiloxKey _key;
    private readonly HomeCells _cells;
    // The vehicles of every cell asked for so far, never emptied: a few hundred bytes for each cell.
    private readonly ConcurrentDictionary<(int Band, int Column), HomeCell> _homes = new();

    // Networks and allowed points under one limit; routes, which are small and need no network once planned,
    // under their own, so that a repeated request builds no network.
    private readonly RoadCache _cache;
    private readonly RoadCache _routes;
    private readonly SemaphoreSlim _loading = new(MapRequestsAtOnce);
    private long _cellsLoaded;
    private long _nodesLoaded;

    public GroundTargets(WorldOptions options, IMapSource map)
    {
        _options = options;
        _map = map;
        _key = RandomKeys.ForPurpose(options.Seed, Purpose);
        _cells = new HomeCells(options.GroundCellMetres);
        _cache = new RoadCache(options.MaxCachedRoadBytes);
        _routes = new RoadCache(options.MaxCachedRouteBytes);
    }

    public static SeedUse Seed(ulong seed) => new(Purpose, seed);

    // For a measuring run: road networks built and their nodes, repeated builds included.
    internal (long Cells, long Nodes) Loaded => (Interlocked.Read(ref _cellsLoaded), Interlocked.Read(ref _nodesLoaded));

    public async ValueTask<SourceResult<Target>> InAsync(GeoBounds area, DateTimeOffset[] times, CancellationToken ct)
    {
        (int Band, int Column)[] cells = [.. _cells.Near(area, _options.GroundReachMetres)];
        var found = new (HomeCell Home, List<Target> Targets)[cells.Length];
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_options.RouteTimeout);
        try
        {
            // Neighbours are worked on one after another, so that the map parses their shared tiles once.
            // The results keep the order of the cells.
            await Parallel.ForEachAsync(
                Enumerable.Range(0, cells.Length).OrderBy(i => Together(cells[i])),
                new ParallelOptions { CancellationToken = limit.Token, MaxDegreeOfParallelism = CellsAtOnce },
                async (i, stop) => found[i] = await CellAsync(cells[i], area, times, stop).ConfigureAwait(false))
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested && limit.IsCancellationRequested)
        {
            throw new DataUnavailableException(
                "world.routes",
                "the routes of the ground targets were not ready within the time limit; a new attempt goes on where this one stopped",
                true, e);
        }

        var targets = ImmutableArray.CreateBuilder<Target>();
        var credits = new List<DataCredit>();
        var notices = new List<Notice>();
        bool roads = false;
        foreach ((HomeCell home, List<Target> inside) in found)
        {
            targets.AddRange(inside);
            credits.AddRange(home.Credits);
            notices.AddRange(home.Notices.Where(n => notices.All(known => known.Code != n.Code)));
            roads |= home.HasRoads;
        }

        if (!roads)
        {
            notices.Add(new Notice("roads.unavailable", "No ground vehicles: the map has no roads here."));
        }

        return new SourceResult<Target>(targets.ToImmutable(), new CreditSet([.. credits]), [.. notices]);
    }

    // The bits of band and column taken in turn.
    internal static ulong Together((int Band, int Column) cell)
    {
        ulong key = 0;
        for (int bit = 0; bit < 32; bit++)
        {
            key |= ((ulong)((cell.Column >> bit) & 1) << (2 * bit)) | ((ulong)((cell.Band >> bit) & 1) << ((2 * bit) + 1));
        }

        return key;
    }

    private async ValueTask<(HomeCell, List<Target>)> CellAsync(
        (int Band, int Column) cell, GeoBounds area, DateTimeOffset[] times, CancellationToken ct)
    {
        RoadNetwork? network = null;
        if (!_homes.TryGetValue(cell, out HomeCell? home))
        {
            (network, CreditSet credits, ImmutableArray<Notice> notices) = await LoadAsync(cell, ct).ConfigureAwait(false);
            home = _homes.GetOrAdd(cell, Homes(cell, network, [.. credits], notices));
        }

        var targets = new List<Target>();
        for (int i = 0; i < home.Vehicles.Length; i++)
        {
            Vehicle vehicle = home.Vehicles[i];
            var states = new TargetState[times.Length];
            bool inside = false, hidden = false;
            for (int t = 0; t < times.Length; t++)
            {
                ct.ThrowIfCancellationRequested();
                (long trip, long since) = Trip(vehicle, times[t]);
                long period = _options.GroundPeriod.Ticks;
                var key = new CacheKey(cell.Band, cell.Column, i, trip);
                if (_routes.Get(key) is not Journey journey)
                {
                    network ??= _cache.Get(CacheKey.Network(cell)) as RoadNetwork
                        ?? (await LoadAsync(cell, ct).ConfigureAwait(false)).Network;
                    journey = Plan(network, cell, vehicle, trip, ct);
                    _routes.Add(key, journey, journey.Bytes);
                }

                (states[t], bool tunnel) = journey.At((since - (trip * period)) / (double)TimeSpan.TicksPerSecond);
                hidden |= tunnel;
                inside |= area.Contains(states[t].Position.Point);
            }

            // A vehicle in a tunnel is not seen by any radar.
            if (inside && !hidden)
            {
                targets.Add(new Target(vehicle.Id, TargetType.Ground, vehicle.Size, states) { StandsOnGround = true });
            }
        }

        // While the network is here: the trip after each one asked for, which would otherwise need it again.
        if (network is not null)
        {
            for (int i = 0; i < home.Vehicles.Length; i++)
            {
                foreach (long trip in times.Select(time => Trip(home.Vehicles[i], time).Number + 1).Distinct())
                {
                    ct.ThrowIfCancellationRequested();
                    var key = new CacheKey(cell.Band, cell.Column, i, trip);
                    if (_routes.Get(key) is null)
                    {
                        Journey next = Plan(network, cell, home.Vehicles[i], trip, ct);
                        _routes.Add(key, next, next.Bytes);
                    }
                }
            }
        }

        return (home, targets);
    }

    // The number of the trip that a vehicle is on, and the ticks since trip 0 started.
    private (long Number, long Since) Trip(Vehicle vehicle, DateTimeOffset time)
    {
        long since = time.UtcTicks - vehicle.OffsetTicks, period = _options.GroundPeriod.Ticks;
        return ((since / period) - (since % period < 0 ? 1 : 0), since);
    }

    private async ValueTask<(RoadNetwork Network, CreditSet Credits, ImmutableArray<Notice> Notices)> LoadAsync(
        (int Band, int Column) cell, CancellationToken ct)
    {
        GeoPoint centre = Centre(cell);
        double reach = _options.GroundReachMetres;
        double north = reach / MetresPerDegree * 1.01;
        double south = Math.Max(-90, centre.LatitudeDegrees - north), top = Math.Min(90, centre.LatitudeDegrees + north);
        double east = north / Math.Max(0.01, Math.Cos(Math.Max(Math.Abs(south), Math.Abs(top)) * Math.PI / 180));
        var bounds = new GeoBounds(
            south, RoadPoint.Turned(centre.LongitudeDegrees - east),
            top, RoadPoint.Turned(centre.LongitudeDegrees + east));

        await _loading.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            MapData data = await _map.GetFeaturesAsync(bounds, MapLayers.Roads, ct).ConfigureAwait(false);
            RoadNetwork network = RoadNetwork.Build(RoadPlane.At(centre), data.Ways, reach, ct);
            _cache.Add(CacheKey.Network(cell), network, network.Bytes);
            Interlocked.Increment(ref _cellsLoaded);
            Interlocked.Add(ref _nodesLoaded, network.Nodes.Length);
            return (network, new CreditSet([_map.Descriptor.Credit, .. data.Credits]), data.Notices);
        }
        finally
        {
            _loading.Release();
        }
    }

    private GeoPoint Centre((int Band, int Column) cell)
    {
        double step = 360.0 / _cells.Columns(cell.Band);
        return new GeoPoint(
            _cells.South(cell.Band) + (_cells.BandDegrees / 2), (cell.Column * step) - 180 + (step / 2));
    }

    // The vehicles that a cell is the home of; none without a road inside it.
    private HomeCell Homes(
        (int Band, int Column) cell, RoadNetwork network, ImmutableArray<DataCredit> credits, ImmutableArray<Notice> notices)
    {
        double step = 360.0 / _cells.Columns(cell.Band);
        RoadPoint southWest = RoadPoint.Of(new GeoPoint(_cells.South(cell.Band), (cell.Column * step) - 180));
        long height = (long)Math.Round(_cells.BandDegrees / RoadPoint.Unit);
        long width = (long)Math.Round(step / RoadPoint.Unit);
        int[] inside =
        [
            .. Enumerable.Range(0, network.Nodes.Length).Where(n =>
            {
                RoadPoint node = network.Nodes[n];
                long up = (long)node.Latitude - southWest.Latitude;
                long across = RoadPoint.Across(southWest.Longitude, node.Longitude);
                return up >= 0 && up < height && across >= 0 && across < width && network.IsOpen(n);
            }),
        ];

        PhiloxKey cellKey = RandomKeys.Derive(_key, new PhiloxBlock((uint)cell.Band, (uint)cell.Column, 0, 0));
        PhiloxKey counting = RandomKeys.Derive(cellKey, default);
        int count = inside.Length == 0
            ? 0
            : (int)Math.Floor((_options.GroundTargetsPerSquareKilometre * _cells.SquareKilometres(cell.Band))
                + Unit(Philox.Generate(counting, default).Word0));

        var vehicles = ImmutableArray.CreateBuilder<Vehicle>(count);
        for (int i = 0; i < count; i++)
        {
            PhiloxKey key = RandomKeys.Derive(cellKey, new PhiloxBlock((uint)i + 1, 0, 0, 0));
            PhiloxBlock identity = Philox.Generate(key, default);
            PhiloxBlock how = Philox.Generate(key, new PhiloxBlock(0, 0, 2, 0));
            vehicles.Add(new Vehicle(
                ((ulong)identity.Word0 << 32) | identity.Word1,
                Unit(how.Word1) < _options.TruckShare ? new TargetSize(16.5, 2.55, 4) : new TargetSize(4.5, 1.8, 1.5),
                (long)(Unit(how.Word0) * _options.GroundPeriod.Ticks),
                key,
                network.Nodes[inside[Pick(identity.Word2, inside.Length)]]));
        }

        return new HomeCell(vehicles.ToImmutable(), network.Nodes.Length > 0, credits, notices);
    }

    // The route of one period: from the point of this period to the point of the next one.
    private Journey Plan(
        RoadNetwork network, (int Band, int Column) cell, Vehicle vehicle, long trip, CancellationToken ct)
    {
        int home = Array.BinarySearch(network.Nodes, vehicle.Home);
        if (home < 0)
        {
            throw new DataUnavailableException("world.routes", "the map changed while it was in use", false);
        }

        long limit = (long)(_options.GroundPeriod.TotalMilliseconds * ReachedShare);
        var key = new CacheKey(cell.Band, cell.Column, -2 - home, 0);
        if (_cache.Get(key) is not int[] allowed)
        {
            allowed = network.Allowed(home, limit, ct);
            _cache.Add(key, allowed, 100 + (4L * allowed.Length));
        }

        int Point(long number) => allowed[Pick(
            Philox.Generate(vehicle.Key, new PhiloxBlock((uint)number, (uint)(number >> 32), 1, 0)).Word0,
            allowed.Length)];

        int from = Point(trip), to = Point(trip + 1);
        (int[] nodes, RoadEdge[] edges) = network.Route(from, to, ct)
            ?? throw new InvalidOperationException("Two allowed points are not connected.");
        return Journey.Along(network, nodes, edges);
    }

    private static int Pick(uint word, int count) => (int)(((ulong)word * (ulong)count) >> 32);

    private static double Unit(uint word) => word / 4_294_967_296.0;

    private sealed record Vehicle(ulong Id, TargetSize Size, long OffsetTicks, PhiloxKey Key, RoadPoint Home);

    private sealed record HomeCell(
        ImmutableArray<Vehicle> Vehicles, bool HasRoads, ImmutableArray<DataCredit> Credits,
        ImmutableArray<Notice> Notices);

    // One route with its times; a copy, so that it does not hold on to the network.
    private sealed class Journey
    {
        // The slope is read 15 m ahead of a vehicle and behind it; the rest is room (start value).
        private const double OffTerrainMetres = GroundMotion.ReachMetres + 5;

        private readonly RoadPoint[] _points;
        private readonly double[] _times;
        private readonly (double East, double North)[] _offsets;
        private readonly bool[] _tunnels;
        private readonly bool[] _bridges;
        private readonly double _standing;

        private Journey(
            RoadPoint[] points, double[] times, (double, double)[] offsets, bool[] tunnels, bool[] bridges, double standing)
        {
            (_points, _times, _offsets, _tunnels, _bridges, _standing) = (points, times, offsets, tunnels, bridges, standing);
        }

        public long Bytes => 200 + (34L * _points.Length);

        public static Journey Along(RoadNetwork network, int[] nodes, RoadEdge[] edges)
        {
            var points = new RoadPoint[nodes.Length];
            var times = new double[nodes.Length];
            var offsets = new (double, double)[edges.Length];
            var tunnels = new bool[edges.Length];
            var bridges = new bool[edges.Length];
            for (int i = 0; i < nodes.Length; i++)
            {
                points[i] = network.Nodes[nodes[i]];
                if (i > 0)
                {
                    times[i] = times[i - 1] + (edges[i - 1].Milliseconds / 1000.0);
                    offsets[i - 1] = network.Plane.Offset(points[i - 1], points[i]);
                    tunnels[i - 1] = edges[i - 1].Tunnel;
                    bridges[i - 1] = edges[i - 1].Bridge;
                }
            }

            // A vehicle that does not move faces along one of the roads that leave its place.
            double standing = 0;
            if (edges.Length == 0 && network.Neighbour(nodes[0]) is int next)
            {
                (double east, double north) = network.Plane.Offset(points[0], network.Nodes[next]);
                standing = Heading(east, north);
            }

            return new Journey(points, times, offsets, tunnels, bridges, standing);
        }

        // Where the vehicle is so many seconds after the start of its period, and whether that is in a tunnel.
        public (TargetState State, bool Tunnel) At(double seconds)
        {
            if (_offsets.Length == 0)
            {
                return (State(_points[0].Latitude, _points[0].Longitude, default, default, _standing), false);
            }

            // The speed is that of the stretch times a factor that rises from 0 to 1 and falls to 0 again at the
            // end, which adds the time of one rise to the trip.
            double total = _times[^1], ramp = Math.Min(RampSeconds, total), end = total + ramp;
            (double along, double factor, double rate) =
                seconds >= end ? (total, 0.0, 0.0)
                : seconds < ramp ? (seconds * seconds / (2 * ramp), seconds / ramp, 1 / ramp)
                : seconds > total ? (total - ((end - seconds) * (end - seconds) / (2 * ramp)), (end - seconds) / ramp, -1 / ramp)
                : (seconds - (ramp / 2), 1.0, 0.0);

            int found = Array.BinarySearch(_times, along);
            int i = Math.Clamp(found >= 0 ? found : ~found - 1, 0, _offsets.Length - 1);
            double duration = _times[i + 1] - _times[i];
            double share = Math.Clamp((along - _times[i]) / duration, 0, 1);
            (double east, double north) = _offsets[i];
            RoadPoint from = _points[i], to = _points[i + 1];
            return (
                State(
                    from.Latitude + (share * ((double)to.Latitude - from.Latitude)),
                    from.Longitude + (share * RoadPoint.Across(from.Longitude, to.Longitude)),
                    (east / duration * factor, north / duration * factor),
                    (east / duration * rate, north / duration * rate),
                    Heading(east, north)) with { RoadLeavesTerrain = LeavesTerrain(i, share) },
                _tunnels[i] && along < total && (along > _times[i] || (i > 0 && _tunnels[i - 1])));
        }

        // Whether a bridge or a tunnel is within reach along the route, at a share of a stretch.
        private bool LeavesTerrain(int stretch, double share)
        {
            double length = Length(stretch), behind = share * length, ahead = length - behind;
            bool leaves = _bridges[stretch] || _tunnels[stretch];
            for (int i = stretch - 1; !leaves && i >= 0 && behind <= OffTerrainMetres; i--)
            {
                leaves = _bridges[i] || _tunnels[i];
                behind += Length(i);
            }

            for (int i = stretch + 1; !leaves && i < _offsets.Length && ahead <= OffTerrainMetres; i++)
            {
                leaves = _bridges[i] || _tunnels[i];
                ahead += Length(i);
            }

            return leaves;
        }

        private double Length(int stretch)
        {
            (double east, double north) = _offsets[stretch];
            return Math.Sqrt((east * east) + (north * north));
        }

        private static double Heading(double east, double north) =>
            (double.RadiansToDegrees(Math.Atan2(east, north)) + 360) % 360;

        private static TargetState State(
            double latitude, double longitude, (double East, double North) velocity,
            (double East, double North) acceleration, double heading) => new(
            new GeoPosition(
                latitude * RoadPoint.Unit, RoadPoint.Turned(longitude * RoadPoint.Unit), 0,
                VerticalReference.MeanSeaLevel),
            new Velocity(velocity.East, velocity.North, 0),
            new Acceleration(acceleration.East, acceleration.North, 0),
            heading);
    }
}
