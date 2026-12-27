using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Shared;

namespace Xpleria.Xraypro.Mti;

/// <summary>A moving target indication radar: plots and tracks of one kind of target in a sector.</summary>
public sealed class MtiRadar
{
    private const string Purpose = "mti";

    // Radius of a sphere for the Earth, and the usual enlargement of it for refraction.
    private const double EarthRadius = 6_371_000;
    private const double Refraction = 4.0 / 3;

    private static readonly string Version = typeof(MtiRadar).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    private readonly ITargetSource _targets;
    private readonly IPlatformSource? _platforms;
    private readonly ISceneSource? _terrain;
    private readonly MtiOptions _options;

    /// <summary>
    /// The usual elevation for <see cref="RequestConvention.ToScan"/>: level, 180 degrees high, so that no target is left out because of its height.
    /// </summary>
    public static ScanDefaults Defaults { get; } = new(0, 180);

    // For a measuring run: stage times.
    internal Action<string>? Trace { get; set; }

    /// <summary>Creates the radar.</summary>
    /// <param name="targets">What there is to detect.</param>
    /// <param name="platforms">Where the radar aircraft are, for requests that name one.</param>
    /// <param name="terrain">
    /// The terrain that hides targets. Without it only the horizon of a smooth Earth does, and a notice says so.
    /// </param>
    /// <param name="options">Profiles and limits.</param>
    /// <exception cref="ArgumentException">An option is not in its range.</exception>
    public MtiRadar(
        ITargetSource targets, IPlatformSource? platforms = null, ISceneSource? terrain = null,
        MtiOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        _targets = targets;
        _platforms = platforms;
        _terrain = terrain;
        _options = options ?? new MtiOptions();
        Check(_options);
    }

    /// <summary>One scan. The same request gives the same result.</summary>
    /// <exception cref="InvalidRequestException">The request is incomplete or contradicts itself.</exception>
    /// <exception cref="RequestTooLargeException">The range is farther than the options allow.</exception>
    public async ValueTask<MtiScan> ScanAsync(MtiRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        MtiProfile profile = request.Type switch
        {
            TargetType.Air => _options.Air,
            TargetType.Ground => _options.Ground,
            TargetType.Maritime => _options.Maritime,
            _ => throw new InvalidRequestException(nameof(request.Type), "air, ground or maritime is expected."),
        };
        Scan scan = request.Scan ?? throw new InvalidRequestException(nameof(request.Scan), "a scan is expected.");
        (PlatformState radar, DateTimeOffset time) = Radar(request);
        var frame = new LocalFrame(radar.Position);
        Sector sector = scan.Sector;
        var notices = new List<Notice>();

        double farthest = sector.MaximumRangeMetres;
        if (radar.RegionRadiusMetres is double region)
        {
            if (!(region > 0 && double.IsFinite(region)))
            {
                throw new InvalidRequestException(nameof(request.Radar), "a region radius above 0 is expected.");
            }

            double edge = RegionEdge.SlantRangeMetres(region, radar.Position.HeightMetres);
            if (farthest > edge)
            {
                farthest = edge;
                notices.Add(new Notice("range.clipped-to-region", "The range ends at the edge of the aircraft's region."));
            }
        }

        if (farthest > _options.MaximumRangeMetres)
        {
            throw new RequestTooLargeException(FormattableString.Invariant(
                $"a range of up to {_options.MaximumRangeMetres / 1000} km is expected."));
        }

        SourceResult<Target> found = await _targets.GetTargetsAsync(
            new TargetQuery(Around(radar.Position.Point, farthest), request.Type, [time], radar), ct)
            .ConfigureAwait(false);
        notices.AddRange(found.Notices);
        CreditSet credits = found.Credits;
        TerrainResult? terrain = null;
        TerrainMask? mask = null;
        string? datum = null;
        if (_terrain is null)
        {
            notices.Add(new Notice(
                "mti.no-terrain", "Hills are ignored: without height data only the Earth's curve hides targets."));
        }
        else
        {
            long from = Stopwatch.GetTimestamp();
            terrain = await _terrain.GetTerrainAsync(
                TerrainRequest(radar.Position.Point, sector, farthest, time, request.Type), ct).ConfigureAwait(false);
            Lap("terrain, all of it", from);
            from = Stopwatch.GetTimestamp();
            mask = new TerrainMask(terrain);
            Lap("mask", from);
            datum = terrain.Terrain.Datum.Name;
            credits = new CreditSet([.. found.Credits, .. terrain.Credits]);
            notices.AddRange(terrain.Notices);
            notices.Add(new Notice("mti.terrain", FormattableString.Invariant(
                $"Ground heights: {terrain.Origin.SourceId}, {terrain.Origin.DatasetVersion}.")));
        }

        long targetsFrom = Stopwatch.GetTimestamp();
        PhiloxKey key = RandomKeys.ForMeasurement(request.MeasurementSeed, Purpose, radar.Position, time);
        var plots = ImmutableArray.CreateBuilder<Plot>();
        var seen = ImmutableArray.CreateBuilder<Target>();
        bool heightAssumed = false, climbUnknown = false;
        foreach (Target item in found.Items.Where(t => t.Type == request.Type).OrderBy(t => t.Id))
        {
            ct.ThrowIfCancellationRequested();
            (Target target, bool onTerrain) = Placed(item, terrain, mask);
            TargetState state = target.States[0];
            LocalPoint at = frame.ToLocal(state.Position);
            PolarPoint polar = PolarPoint.Between(default, at);

            // Not the range cut for the region: a target high above the radar is inside the region and farther away
            // than its edge on the ground. The region is tested by itself.
            if (polar.RangeMetres < sector.MinimumRangeMetres || polar.RangeMetres > sector.MaximumRangeMetres
                || Math.Abs(Math.IEEERemainder(polar.AzimuthDegrees - sector.CentreAzimuthDegrees, 360))
                    > (sector.AzimuthOpeningDegrees / 2) + 1e-9
                || Math.Abs(polar.ElevationDegrees - sector.CentreElevationDegrees) > sector.ElevationOpeningDegrees / 2
                || !radar.IsInRegion(state.Position.Point))
            {
                continue;
            }

            heightAssumed |= target.StandsOnGround && mask is null;
            if (mask is not null && !onTerrain)
            {
                mask.HasGaps = true;
            }

            bool visible = mask is not null && onTerrain
                ? mask.Sees(radar.Position, state.Position, target.Size.HeightMetres)
                : AboveHorizon(radar.Position, state.Position, target.Size.HeightMetres);
            if (!visible)
            {
                continue;
            }

            seen.Add(target);
            climbUnknown |= terrain is not null && onTerrain && !GroundMotion.KnowsSlopes(terrain)
                && GroundMotion.ClimbsWithTerrain(target, state);

            // The target's own velocity, turned into the radar's level frame; the line of sight points away.
            LocalVector speed = frame.ToLocalDirection(state.Position.Point, state.Velocity.Vector);
            double approaching = polar.RangeMetres > 0
                ? -((speed.East * at.EastMetres) + (speed.North * at.NorthMetres) + (speed.Up * at.UpMetres))
                    / polar.RangeMetres
                : 0;
            var draws = new Draws(key, target.Id, 0);
            if (Math.Abs(approaching) < profile.MinimumSpeedMetresPerSecond
                || draws.Uniform(0) >= profile.DetectionProbability)
            {
                continue;
            }

            double azimuthError = profile.AzimuthErrorInBeams * scan.BeamWidthDegrees;
            (double first, double second) = draws.Normal();
            plots.Add(Measured(
                frame, time, Math.Max(0, polar.RangeMetres + (first * profile.RangeErrorMetres)),
                polar.AzimuthDegrees + (second * azimuthError), polar.ElevationDegrees, approaching,
                profile.RangeErrorMetres, azimuthError) with
            {
                TargetId = _options.ExposeTargetIds ? target.Id : null,
            });
        }

        Lap("targets, with visibility", targetsFrom);
        FalseAlarms(plots, key, frame, radar, time, scan, farthest, profile);

        IReadOnlyList<Track> tracks = await _options.TrackSource.GetTracksAsync(
            new TrackContext(plots.ToImmutable(), scan, radar, time, seen.ToImmutable()), ct).ConfigureAwait(false);

        if (heightAssumed)
        {
            notices.Add(new Notice(
                "mti.ground-height-assumed",
                "Ground targets may be placed wrongly: their height is taken as 0 m."));
        }

        if (climbUnknown)
        {
            notices.Add(new Notice(
                "mti.climb-unknown",
                "Vehicles are taken to drive level: the ground heights come from a surface model, which gives no usable slopes."));
        }

        if (mask?.HasGaps == true)
        {
            notices.Add(new Notice("mti.terrain-gaps", "Some ground heights are missing; nothing is hidden behind ground there."));
        }

        return new MtiScan
        {
            Type = request.Type,
            Plots = plots.ToImmutable(),
            Tracks = tracks,
            Info = new ProductInfo
            {
                Time = time,
                Seeds = [.. _targets.Seeds, new SeedUse(Purpose, request.MeasurementSeed)],
                LibraryVersion = Version,
                Radar = radar,
                Credits = credits,
                VerticalDatum = datum,
                Profiles = [_options.ProfileName],
                Notices = [.. notices.Distinct()],
            },
        };
    }

    private void Lap(string stage, long from) => Trace?.Invoke(FormattableString.Invariant(
        $"  stage mti {stage}: {Stopwatch.GetElapsedTime(from).TotalSeconds:F3} s"));

    private (PlatformState Radar, DateTimeOffset Time) Radar(MtiRequest request)
    {
        if ((request.PlatformId is null) == (request.Radar is null))
        {
            throw new InvalidRequestException(
                nameof(request.PlatformId), "either the aircraft's identity or the radar's state is expected.");
        }

        if (request.Radar is PlatformState given)
        {
            DateTimeOffset at = request.Time ?? given.Time;
            return (given with { Time = at }, at);
        }

        if (_platforms is null)
        {
            throw new InvalidRequestException(
                nameof(request.PlatformId), "a platform source is needed to find an aircraft by identity.");
        }

        DateTimeOffset time = request.Time ?? _options.Clock.GetUtcNow();
        return (_platforms.GetState(request.PlatformId!, time), time);
    }

    // A target that stands on the ground gets the ground of the terrain, at the same place, and climbs with it. The
    // second value is false if there is no ground to compare with: then the target is treated as without terrain.
    private static (Target Target, bool OnTerrain) Placed(Target target, TerrainResult? terrain, TerrainMask? mask)
    {
        if (!target.StandsOnGround)
        {
            return (target, true);
        }

        TargetState state = target.States[0];
        double ground = mask?.HeightAt(state.Position) ?? double.NaN;
        bool known = double.IsFinite(ground);
        GeoPosition place = new(
            state.Position.LatitudeDegrees, state.Position.LongitudeDegrees, known ? ground : 0,
            VerticalReference.MeanSeaLevel);
        Velocity velocity = known ? GroundMotion.VelocityOn(terrain!, target, state) : state.Velocity;
        return (target with { States = [state with { Position = place, Velocity = velocity }] }, known);
    }

    // What the sector covers, whatever targets there are: a scene source may pick its data by the area.
    private SceneRequest TerrainRequest(
        GeoPoint below, Sector sector, double farthest, DateTimeOffset time, TargetType type)
    {
        GeoBounds area;
        if (sector.AzimuthOpeningDegrees > 180)
        {
            area = Around(below, farthest);
        }
        else
        {
            int parts = Math.Max(1, (int)Math.Ceiling(sector.AzimuthOpeningDegrees / 5));
            var points = new List<GeoPoint> { below };
            for (int i = 0; i <= parts; i++)
            {
                double azimuth = sector.CentreAzimuthDegrees + (sector.AzimuthOpeningDegrees * ((double)i / parts - 0.5));
                points.Add(Geodesy.From(below, azimuth, farthest * 1.01).Point);
            }

            area = GeoBounds.From(points);
        }

        return new SceneRequest
        {
            Frame = new LocalFrame(
                new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel)),
            RequestedArea = SceneFootprint.FromSector(below, sector, farthest),
            LoadedArea = type == TargetType.Ground ? Wider(area, GroundMotion.ReachMetres) : area,
            SmallestDetailMetres = Math.Max(_options.TerrainDetailMetres, farthest / 2_000),
            Time = time,
            SurfacePolicy = SurfaceModelPolicy.UseWithoutObjects,
        };
    }

    // The slope under a vehicle at the edge of the sector is read on both sides of it. A degree of latitude is nowhere
    // shorter than 110 km.
    private static GeoBounds Wider(GeoBounds area, double metres)
    {
        double up = metres / 110_000;
        double south = Math.Max(-90, area.SouthDegrees - up), north = Math.Min(90, area.NorthDegrees + up);
        double width = area.EastDegrees - area.WestDegrees;
        width += width < 0 ? 360 : 0;
        double sideways = up / Math.Cos(Math.Max(-south, north) * Math.PI / 180);
        return width + (2 * sideways) < 360 && south > -90 && north < 90
            ? new GeoBounds(south, Turned(area.WestDegrees - sideways), north, Turned(area.EastDegrees + sideways))
            : new GeoBounds(south, -180, north, 180);
    }

    private static double Turned(double longitude) => longitude - (360 * Math.Floor((longitude + 180) / 360));

    // Bounds around every point within a ground distance of the centre, with 1 % to spare.
    private static GeoBounds Around(GeoPoint centre, double metres)
    {
        double angle = metres * 1.01 / EarthRadius;
        double reach = angle * 180 / Math.PI;
        double south = centre.LatitudeDegrees - reach, north = centre.LatitudeDegrees + reach;
        if (south <= -90 || north >= 90)
        {
            return new GeoBounds(Math.Max(-90, south), -180, Math.Min(90, north), 180);
        }

        double sideways = Math.Asin(Math.Sin(angle) / Math.Cos(centre.LatitudeDegrees * Math.PI / 180))
            * 180 / Math.PI;
        return new GeoBounds(
            south, Turned(centre.LongitudeDegrees - sideways), north, Turned(centre.LongitudeDegrees + sideways));
    }

    // Two points see each other over a smooth Earth if they are not farther apart than their two horizons. The top of
    // the target counts, as over terrain.
    private static bool AboveHorizon(GeoPosition radar, GeoPosition target, double targetHeightMetres)
    {
        static double Horizon(double height) => Math.Sqrt(2 * Refraction * EarthRadius * Math.Max(0, height));
        return Geodesy.Between(radar.Point, target.Point).DistanceMetres
            <= Horizon(radar.HeightMetres) + Horizon(target.HeightMetres + targetHeightMetres);
    }

    private static Plot Measured(
        LocalFrame frame, DateTimeOffset time, double range, double azimuth, double elevation, double speed,
        double rangeError, double azimuthError)
    {
        azimuth -= 360 * Math.Floor(azimuth / 360);
        return new Plot
        {
            Time = time,
            SlantRangeMetres = range,
            AzimuthDegrees = azimuth,
            ElevationDegrees = elevation,
            LineOfSightSpeedMetresPerSecond = speed,
            Position = Place(frame, range, azimuth, elevation),
            RangeErrorMetres = rangeError,
            AzimuthErrorDegrees = azimuthError,
        };
    }

    private static GeoPosition Place(LocalFrame frame, double range, double azimuth, double elevation)
    {
        (double sin, double cos) = Trigonometry.SinCos(azimuth * Math.PI / 180);
        (double up, double flat) = Trigonometry.SinCos(elevation * Math.PI / 180);
        return frame.ToGeographic(new LocalPoint(range * flat * sin, range * flat * cos, range * up));
    }

    // The elevation at which a place in this range and direction has a height; null if there is none, as on the ground
    // nearer than the radar's own height. A sphere gives the angle, and what the place then misses of the height is
    // added to the height asked of the sphere. So the frame alone decides, and it is what turns the plot into a position.
    private static double? ElevationAt(LocalFrame frame, double range, double azimuth, double height)
    {
        double radar = frame.Origin.HeightMetres, asked = height;
        for (int i = 0; i < 10 && range > 0; i++)
        {
            double sine = (((asked - radar) * ((2 * EarthRadius) + asked + radar)) - (range * range))
                / (2 * range * (EarthRadius + radar));
            double elevation = Math.Asin(Math.Clamp(sine, -1, 1)) * 180 / Math.PI;
            double missing = height - Place(frame, range, azimuth, elevation).HeightMetres;
            if (Math.Abs(missing) < 0.01)
            {
                return elevation;
            }

            asked += missing;
        }

        return null;
    }

    // False plots, spread evenly over range and azimuth, at sea level (air: at 2 to 11 km height). One that has no such
    // place in its range, or has it outside the sector's elevations or the region, is left out.
    private void FalseAlarms(
        ImmutableArray<Plot>.Builder plots, PhiloxKey key, LocalFrame frame, PlatformState radar,
        DateTimeOffset time, Scan scan, double farthest, MtiProfile profile)
    {
        Sector sector = scan.Sector;
        if (_options.FalseAlarmsPerScan <= 0 || farthest <= sector.MinimumRangeMetres)
        {
            return;
        }

        int count = (int)Math.Floor(_options.FalseAlarmsPerScan + new Draws(key, 0, 1).Uniform(0));
        for (int i = 0; i < count; i++)
        {
            var draws = new Draws(key, (ulong)i, 2);
            double range = sector.MinimumRangeMetres + (draws.Uniform(0) * (farthest - sector.MinimumRangeMetres));
            double azimuth = sector.CentreAzimuthDegrees + ((draws.Uniform(1) - 0.5) * sector.AzimuthOpeningDegrees);
            double height = profile == _options.Air ? 2_000 + (9_000 * draws.Uniform(2)) : 0;
            if (ElevationAt(frame, range, azimuth, height) is not double elevation
                || Math.Abs(elevation - sector.CentreElevationDegrees) > sector.ElevationOpeningDegrees / 2
                || !radar.IsInRegion(Place(frame, range, azimuth, elevation).Point))
            {
                continue;
            }

            double speed = profile.MinimumSpeedMetresPerSecond * (1 + (9 * draws.Uniform(3)));
            plots.Add(Measured(
                frame, time, range, azimuth, elevation, (i & 1) == 0 ? speed : -speed,
                profile.RangeErrorMetres, profile.AzimuthErrorInBeams * scan.BeamWidthDegrees));
        }
    }

    private static void Check(MtiOptions options)
    {
        foreach (MtiProfile profile in new[] { options.Air, options.Ground, options.Maritime })
        {
            if (profile is null || !(profile.DetectionProbability is >= 0 and <= 1)
                || !(profile.RangeErrorMetres >= 0 && double.IsFinite(profile.RangeErrorMetres))
                || !(profile.AzimuthErrorInBeams >= 0 && double.IsFinite(profile.AzimuthErrorInBeams))
                || !(profile.MinimumSpeedMetresPerSecond >= 0 && double.IsFinite(profile.MinimumSpeedMetresPerSecond)))
            {
                throw new ArgumentException(
                    "A probability from 0 to 1 and errors and speeds of 0 or more are expected.", nameof(options));
            }
        }

        if (!(options.FalseAlarmsPerScan is >= 0 and <= 10_000) || !(options.MaximumRangeMetres > 0)
            || !(options.TerrainDetailMetres > 0 && double.IsFinite(options.TerrainDetailMetres)))
        {
            throw new ArgumentException(
                "0 to 10,000 false alarms, and a greatest range and a terrain detail above 0, are expected.", nameof(options));
        }

        ArgumentException.ThrowIfNullOrEmpty(options.ProfileName);
        ArgumentNullException.ThrowIfNull(options.TrackSource);
    }

    // The random numbers of one target, or of one false alarm: they depend on the key and it alone.
    private readonly struct Draws(PhiloxKey key, ulong id, uint use)
    {
        private readonly PhiloxBlock _first = Philox.Generate(key, new PhiloxBlock((uint)id, (uint)(id >> 32), use, 0));
        private readonly PhiloxBlock _second = Philox.Generate(key, new PhiloxBlock((uint)id, (uint)(id >> 32), use, 1));

        // A number from 0 up to but not including 1.
        public double Uniform(int index) => (index switch
        {
            0 => _first.Word0,
            1 => _first.Word1,
            2 => _first.Word2,
            _ => _first.Word3,
        }) / 4_294_967_296.0;

        // Two independent normal numbers (Box and Muller).
        public (double First, double Second) Normal()
        {
            double radius = Math.Sqrt(-2 * Math.Log((_second.Word0 + 1.0) / 4_294_967_296.0));
            (double sin, double cos) = Trigonometry.SinCos(2 * Math.PI * _second.Word1 / 4_294_967_296.0);
            return (radius * cos, radius * sin);
        }
    }
}
