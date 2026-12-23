using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.World.Ground;

namespace Xpleria.Xraypro.World.Maritime;

// The vessels of a world. Like the vehicles on land: each cell of the Earth is the home of some, and what a vessel
// does in a period follows from seed, cell and period number alone. The caches only save work.
internal sealed class MaritimeTargets
{
    private const string Purpose = "maritime targets";
    private const double ReachedShare = 0.2;
    private const double MetresPerDegree = 111_320;
    private const int CellsAtOnce = 4;

    private readonly WorldOptions _options;
    private readonly IMapSource _map;
    private readonly PhiloxKey _key;
    private readonly HomeCells _cells;
    private readonly ConcurrentDictionary<(int Band, int Column), HomeCell> _homes = new();
    private readonly RoadCache _cache;
    private readonly RoadCache _routes;
    private readonly SemaphoreSlim _loading = new(GroundTargets.MapRequestsAtOnce);

    private long _mapTime, _gridTime, _allowedTime, _routeTime;

    // For measuring: the time spent so far, summed over all that runs at once; the home cells and their vessels;
    // and each route as it is planned.
    internal (TimeSpan Map, TimeSpan Grid, TimeSpan Allowed, TimeSpan Routes) Spent => (
        TimeSpan.FromTicks(Interlocked.Read(ref _mapTime)), TimeSpan.FromTicks(Interlocked.Read(ref _gridTime)),
        TimeSpan.FromTicks(Interlocked.Read(ref _allowedTime)), TimeSpan.FromTicks(Interlocked.Read(ref _routeTime)));

    internal (int Cells, int Vessels) Loaded => (_homes.Count, _homes.Values.Sum(home => home.Vessels.Length));

    internal Action<VesselRoute>? Planned { get; set; }

    public MaritimeTargets(WorldOptions options, IMapSource map)
    {
        _options = options;
        _map = map;
        _key = RandomKeys.ForPurpose(options.Seed, Purpose);
        _cells = new HomeCells(options.MaritimeCellMetres);
        _cache = new RoadCache(options.MaxCachedWaterBytes);
        _routes = new RoadCache(options.MaxCachedRouteBytes);
    }

    public static SeedUse Seed(ulong seed) => new(Purpose, seed);

    public async ValueTask<SourceResult<Target>> InAsync(GeoBounds area, DateTimeOffset[] times, CancellationToken ct)
    {
        (int Band, int Column)[] cells = [.. _cells.Near(area, _options.MaritimeReachMetres)];
        var found = new (HomeCell Home, List<Target> Targets)[cells.Length];
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_options.RouteTimeout);
        try
        {
            await Parallel.ForEachAsync(
                Enumerable.Range(0, cells.Length).OrderBy(i => GroundTargets.Together(cells[i])),
                new ParallelOptions { CancellationToken = limit.Token, MaxDegreeOfParallelism = CellsAtOnce },
                async (i, stop) => found[i] = await CellAsync(cells[i], area, times, stop).ConfigureAwait(false))
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested && limit.IsCancellationRequested)
        {
            throw new DataUnavailableException(
                "world.routes",
                "the routes of the maritime targets were not ready within the time limit; a new attempt goes on where this one stopped",
                true, e);
        }

        var targets = ImmutableArray.CreateBuilder<Target>();
        var credits = new List<DataCredit>();
        var notices = new List<Notice>();
        bool water = false;
        foreach ((HomeCell home, List<Target> inside) in found)
        {
            targets.AddRange(inside);
            credits.AddRange(home.Credits);
            notices.AddRange(home.Notices.Where(n => notices.All(known => known.Code != n.Code)));
            water |= home.HasWater;
        }

        if (!water)
        {
            notices.Add(new Notice("water.unavailable", "the map has no water here, so there are no maritime targets"));
        }

        return new SourceResult<Target>(targets.ToImmutable(), new CreditSet([.. credits]), [.. notices]);
    }

    private async ValueTask<(HomeCell, List<Target>)> CellAsync(
        (int Band, int Column) cell, GeoBounds area, DateTimeOffset[] times, CancellationToken ct)
    {
        WaterNetwork? network = null;
        if (!_homes.TryGetValue(cell, out HomeCell? home))
        {
            (network, CreditSet credits, ImmutableArray<Notice> notices) = await LoadAsync(cell, ct).ConfigureAwait(false);
            home = _homes.GetOrAdd(cell, Homes(cell, network, [.. credits], notices));
        }

        var targets = new List<Target>();
        for (int i = 0; i < home.Vessels.Length; i++)
        {
            Vessel vessel = home.Vessels[i];
            var states = new TargetState[times.Length];
            bool inside = false;
            for (int t = 0; t < times.Length; t++)
            {
                ct.ThrowIfCancellationRequested();
                (long trip, long since) = Trip(vessel, times[t]);
                long period = _options.MaritimePeriod.Ticks;
                var key = new CacheKey(cell.Band, cell.Column, i, trip);
                if (_routes.Get(key) is not VesselRoute route)
                {
                    network ??= _cache.Get(CacheKey.Network(cell)) as WaterNetwork
                        ?? (await LoadAsync(cell, ct).ConfigureAwait(false)).Network;
                    route = Plan(network, cell, i, vessel, trip, ct);
                    _routes.Add(key, route, route.Bytes);
                }

                states[t] = route.At((since - (trip * period)) / (double)TimeSpan.TicksPerSecond);
                inside |= area.Contains(states[t].Position.Point);
            }

            if (inside)
            {
                targets.Add(new Target(vessel.Id, TargetType.Maritime, vessel.Size, states) { StandsOnGround = true });
            }
        }

        return (home, targets);
    }

    private (long Number, long Since) Trip(Vessel vessel, DateTimeOffset time)
    {
        long since = time.UtcTicks - vessel.OffsetTicks, period = _options.MaritimePeriod.Ticks;
        return ((since / period) - (since % period < 0 ? 1 : 0), since);
    }

    private async ValueTask<(WaterNetwork Network, CreditSet Credits, ImmutableArray<Notice> Notices)> LoadAsync(
        (int Band, int Column) cell, CancellationToken ct)
    {
        double step = 360.0 / _cells.Columns(cell.Band);
        var centre = new GeoPoint(
            _cells.South(cell.Band) + (_cells.BandDegrees / 2), (cell.Column * step) - 180 + (step / 2));
        double reach = _options.MaritimeReachMetres;
        double north = reach / MetresPerDegree * 1.01;
        double south = Math.Max(-90, centre.LatitudeDegrees - north), top = Math.Min(90, centre.LatitudeDegrees + north);
        double east = north / Math.Max(0.01, Math.Cos(Math.Max(Math.Abs(south), Math.Abs(top)) * Math.PI / 180));
        var bounds = new GeoBounds(
            south, RoadPoint.Turned(centre.LongitudeDegrees - east),
            top, RoadPoint.Turned(centre.LongitudeDegrees + east));

        // Only the map requests are limited here; the grids are limited by the cells worked on at once.
        MapData data;
        await _loading.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            long asked = Stopwatch.GetTimestamp();
            data = await _map.GetFeaturesAsync(bounds, MapLayers.Water, ct).ConfigureAwait(false);
            Interlocked.Add(ref _mapTime, Stopwatch.GetElapsedTime(asked).Ticks);
        }
        finally
        {
            _loading.Release();
        }

        long began = Stopwatch.GetTimestamp();
        WaterNetwork network = WaterNetwork.Build(RoadPlane.At(centre), data.Water, reach, ct);
        Interlocked.Add(ref _gridTime, Stopwatch.GetElapsedTime(began).Ticks);
        _cache.Add(CacheKey.Network(cell), network, network.Bytes);
        return (network, new CreditSet([_map.Descriptor.Credit, .. data.Credits]), data.Notices);
    }

    // The vessels that a cell is the home of, by the water inside it.
    private HomeCell Homes(
        (int Band, int Column) cell, WaterNetwork network, ImmutableArray<DataCredit> credits, ImmutableArray<Notice> notices)
    {
        double step = 360.0 / _cells.Columns(cell.Band);
        RoadPoint southWest = RoadPoint.Of(new GeoPoint(_cells.South(cell.Band), (cell.Column * step) - 180));
        (double west, double south) = network.Plane.Offset(network.Plane.Centre, southWest);
        double width = Math.Round(step / RoadPoint.Unit) * network.Plane.EastMetresPerUnit;
        double height = Math.Round(_cells.BandDegrees / RoadPoint.Unit) * RoadPlane.NorthMetresPerUnit;
        bool any = false;
        var inside = new List<int>();
        for (int node = 0; node < network.Nodes; node++)
        {
            if (!network.IsOpen(node))
            {
                continue;
            }

            any = true;
            Place at = network.At(node);
            if (at.East >= west && at.East < west + width && at.North >= south && at.North < south + height)
            {
                inside.Add(node);
            }
        }

        PhiloxKey cellKey = RandomKeys.Derive(_key, new PhiloxBlock((uint)cell.Band, (uint)cell.Column, 0, 0));
        PhiloxKey counting = RandomKeys.Derive(cellKey, default);
        double squareKilometres = inside.Count * WaterNetwork.Spacing * WaterNetwork.Spacing / 1e6;
        int count = inside.Count == 0
            ? 0
            : (int)Math.Floor((_options.MaritimeTargetsPerSquareKilometre * squareKilometres)
                + Unit(Philox.Generate(counting, default).Word0));

        var vessels = ImmutableArray.CreateBuilder<Vessel>(count);
        for (int i = 0; i < count; i++)
        {
            PhiloxKey key = RandomKeys.Derive(cellKey, new PhiloxBlock((uint)i + 1, 0, 0, 0));
            PhiloxBlock identity = Philox.Generate(key, default);
            PhiloxBlock how = Philox.Generate(key, new PhiloxBlock(0, 0, 2, 0));
            double length = 8 + (42 * Unit(how.Word1));
            vessels.Add(new Vessel(
                ((ulong)identity.Word0 << 32) | identity.Word1,
                new TargetSize(length, length / 4, length / 5),
                _options.MinimumVesselSpeed
                    + ((_options.MaximumVesselSpeed - _options.MinimumVesselSpeed) * Unit(how.Word2)),
                (long)(Unit(how.Word0) * _options.MaritimePeriod.Ticks),
                key,
                inside[Pick(identity.Word2, inside.Count)]));
        }

        return new HomeCell(vessels.ToImmutable(), any, credits, notices);
    }

    // The route of one period: from the place of this period to the place of the next one.
    private VesselRoute Plan(
        WaterNetwork network, (int Band, int Column) cell, int index, Vessel vessel, long trip, CancellationToken ct)
    {
        if (vessel.Home >= network.Nodes || !network.IsOpen(vessel.Home))
        {
            throw new DataUnavailableException("world.routes", "the map changed while it was in use", false);
        }

        var key = new CacheKey(cell.Band, cell.Column, -2 - index, 0);
        if (_cache.Get(key) is not int[] allowed)
        {
            double metres = vessel.Speed * _options.MaritimePeriod.TotalSeconds * ReachedShare;
            long began = Stopwatch.GetTimestamp();
            allowed = network.Reachable(vessel.Home, metres, ct);
            Interlocked.Add(ref _allowedTime, Stopwatch.GetElapsedTime(began).Ticks);
            _cache.Add(key, allowed, 100 + (4L * allowed.Length));
        }

        PhiloxBlock Draw(long number) =>
            Philox.Generate(vessel.Key, new PhiloxBlock((uint)number, (uint)(number >> 32), 1, 0));

        int from = allowed[Pick(Draw(trip).Word0, allowed.Length)];
        int to = allowed[Pick(Draw(trip + 1).Word0, allowed.Length)];
        if (from == to)
        {
            return VesselRoute.Moored(network.Plane, network.At(from), Unit(Draw(trip).Word1) * 2 * Math.PI);
        }

        long start = Stopwatch.GetTimestamp();
        List<Place> way = network.Route(from, to, ct)
            ?? throw new InvalidOperationException("Two allowed places are not connected.");
        VesselRoute route = VesselRoute.Along(network, way, vessel.Speed, ct);
        Interlocked.Add(ref _routeTime, Stopwatch.GetElapsedTime(start).Ticks);
        Planned?.Invoke(route);
        return route;
    }

    private static int Pick(uint word, int count) => (int)(((ulong)word * (ulong)count) >> 32);

    private static double Unit(uint word) => word / 4_294_967_296.0;

    private sealed record Vessel(ulong Id, TargetSize Size, double Speed, long OffsetTicks, PhiloxKey Key, int Home);

    private sealed record HomeCell(
        ImmutableArray<Vessel> Vessels, bool HasWater, ImmutableArray<DataCredit> Credits,
        ImmutableArray<Notice> Notices);
}
