using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.World.Air;
using Xpleria.Xraypro.World.Ground;
using Xpleria.Xraypro.World.Maritime;
using Xpleria.Xraypro.World.Props;

namespace Xpleria.Xraypro.World;

/// <summary>
/// The world around radar aircraft. Everything in it is computed from seed, place and time: nothing is stored
/// or stepped forward, and aircraft do not change it. Ground and maritime targets need a map.
/// </summary>
public sealed class RadarWorld : IPlatformSource, ITargetSource, IPropExtentSource
{
    private readonly AirCells _air;
    private readonly PropSource? _props;
    private readonly GroundTargets? _ground;
    private readonly MaritimeTargets? _maritime;

    internal MaritimeTargets? Maritime => _maritime;

    // For a measuring run.
    internal (long Cells, long Nodes) RoadsLoaded => _ground?.Loaded ?? default;
    private readonly ulong _seed;
    private readonly Lock _changes = new();
    private volatile ImmutableDictionary<string, RadarPlatform> _platforms =
        ImmutableDictionary.Create<string, RadarPlatform>(StringComparer.Ordinal);

    /// <summary>Creates a world.</summary>
    /// <param name="options">Seed and how the world is filled.</param>
    /// <param name="map">The map for props; without it there are none.</param>
    /// <exception cref="ArgumentException">An option is not in its range; the message names it.</exception>
    public RadarWorld(WorldOptions options, IMapSource? map = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Check();
        _seed = options.Seed;
        _air = new AirCells(options);
        _props = map is null ? null : new PropSource(options.Seed, map);
        _ground = map is null ? null : new GroundTargets(options, map);
        _maritime = map is null ? null : new MaritimeTargets(options, map);
    }

    IReadOnlyList<SeedUse> ITargetSource.Seeds =>
        _ground is null
        ? [AirCells.Seed(_seed)]
        : [AirCells.Seed(_seed), GroundTargets.Seed(_seed), MaritimeTargets.Seed(_seed)];

    IReadOnlyList<SeedUse> IPropSource.Seeds => _props?.Seeds ?? [];

    /// <summary>Adds a radar aircraft, or replaces the one with the same identity.</summary>
    /// <exception cref="ArgumentException">The identity is empty, or the radius is not above 0.</exception>
    public void AddOrUpdate(RadarPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentException.ThrowIfNullOrEmpty(platform.Id);
        ArgumentNullException.ThrowIfNull(platform.Trajectory);
        if (!(platform.RegionRadiusMetres > 0 && double.IsFinite(platform.RegionRadiusMetres)))
        {
            throw new ArgumentException("A region radius above 0 is expected.", nameof(platform));
        }

        lock (_changes)
        {
            _platforms = _platforms.SetItem(platform.Id, platform);
        }
    }

    /// <summary>Removes a radar aircraft.</summary>
    /// <returns>Whether there was one with this identity.</returns>
    public bool Remove(string platformId)
    {
        ArgumentNullException.ThrowIfNull(platformId);
        lock (_changes)
        {
            bool known = _platforms.ContainsKey(platformId);
            _platforms = _platforms.Remove(platformId);
            return known;
        }
    }

    /// <inheritdoc/>
    public PlatformState GetState(string platformId, DateTimeOffset time)
    {
        ArgumentNullException.ThrowIfNull(platformId);
        if (!_platforms.TryGetValue(platformId, out RadarPlatform? platform))
        {
            throw new InvalidRequestException(nameof(platformId), "the identity of an aircraft in the world is expected.");
        }

        return platform.Trajectory.At(time) with
        {
            PlatformId = platform.Id,
            RegionRadiusMetres = platform.RegionRadiusMetres,
        };
    }

    /// <summary>
    /// The targets of one kind that are inside the area at any of the times, each with a state for every time.
    /// The radar of the query changes nothing: what lies in its region is for the product to decide.
    /// </summary>
    public ValueTask<SourceResult<Target>> GetTargetsAsync(TargetQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();
        if (query.Type is not (TargetType.Air or TargetType.Ground or TargetType.Maritime))
        {
            throw new InvalidRequestException(nameof(query.Type), "air, ground or maritime is expected.");
        }

        if (query.Times is null || query.Times.Count == 0)
        {
            throw new InvalidRequestException(nameof(query.Times), "at least one time is expected.");
        }

        if (query.Type == TargetType.Maritime)
        {
            return _maritime?.InAsync(query.Area, [.. query.Times], ct)
                ?? ValueTask.FromResult(new SourceResult<Target>(
                    [], new CreditSet([]),
                    [new Notice("water.unavailable", "there are no maritime targets without a map")]));
        }

        if (query.Type == TargetType.Ground)
        {
            return _ground?.InAsync(query.Area, [.. query.Times], ct)
                ?? ValueTask.FromResult(new SourceResult<Target>(
                    [], new CreditSet([]),
                    [new Notice("roads.unavailable", "there are no ground targets without a map")]));
        }

        return ValueTask.FromResult(new SourceResult<Target>(
            AirTargetsIn(query.Area, [.. query.Times], ct), new CreditSet([]), []));
    }

    /// <inheritdoc/>
    public ValueTask<SourceResult<Prop>> GetPropsAsync(GeoBounds area, CancellationToken ct)
    {
        if (_props is not null)
        {
            return _props.GetPropsAsync(area, ct);
        }

        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new SourceResult<Prop>(
            [], new CreditSet([]), [new Notice("map.unavailable", "there are no trees or parked cars without a map")]));
    }

    /// <inheritdoc/>
    public ValueTask<PropExtent> GetExtentAsync(GeoBounds area, CancellationToken ct)
    {
        if (_props is not null)
        {
            return _props.GetExtentAsync(area, ct);
        }

        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new PropExtent(0, null));
    }

    private ImmutableArray<Target> AirTargetsIn(GeoBounds area, DateTimeOffset[] times, CancellationToken ct)
    {
        // A target whose home lies farther from the middle of the area than its loop and the area reach cannot
        // be inside; that saves flying most of the loops. Not used for areas of the size of continents.
        double east = area.EastDegrees >= area.WestDegrees ? area.EastDegrees : area.EastDegrees + 360;
        var middle = new GeoPoint(
            (area.SouthDegrees + area.NorthDegrees) / 2, (area.WestDegrees + east) / 2);
        double size = 0;
        bool small = east - area.WestDegrees <= 40 && area.NorthDegrees - area.SouthDegrees <= 40;
        if (small)
        {
            foreach (double latitude in new[] { area.SouthDegrees, middle.LatitudeDegrees, area.NorthDegrees })
            {
                foreach (double longitude in new[] { area.WestDegrees, middle.LongitudeDegrees, east })
                {
                    size = Math.Max(size, Geodesy.Between(middle, new GeoPoint(latitude, longitude)).DistanceMetres);
                }
            }
        }

        var targets = ImmutableArray.CreateBuilder<Target>();
        foreach ((int band, int column) in _air.Near(area, _air.GreatestReach))
        {
            foreach (AirTarget target in _air.Targets(band, column))
            {
                ct.ThrowIfCancellationRequested();
                if (small)
                {
                    // A rough distance on a sphere is enough to rule a target out, with a margin of 2 %.
                    double limit = (target.Reach + size) * 1.02 + 1_000;
                    if (Rough(middle, target.Path.Centre) > limit)
                    {
                        continue;
                    }
                }

                var states = new TargetState[times.Length];
                bool inside = false;
                for (int i = 0; i < times.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    states[i] = target.At(times[i]);
                    inside |= area.Contains(states[i].Position.Point);
                }

                if (inside)
                {
                    targets.Add(new Target(target.Id, TargetType.Air, target.Size, states));
                }
            }
        }

        return targets.ToImmutable();
    }

    // Great-circle distance on a sphere of the Earth's mean radius.
    private static double Rough(GeoPoint from, GeoPoint to)
    {
        const double radians = Math.PI / 180;
        double half = Math.Sin((to.LatitudeDegrees - from.LatitudeDegrees) * radians / 2);
        double across = Math.Sin((to.LongitudeDegrees - from.LongitudeDegrees) * radians / 2);
        double h = (half * half) + (Math.Cos(from.LatitudeDegrees * radians)
            * Math.Cos(to.LatitudeDegrees * radians) * across * across);
        return 2 * 6_371_000 * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }
}
