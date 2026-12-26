using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Mti;

/// <summary>A request for one MTI scan. Give the aircraft's identity or its state, not both.</summary>
public sealed record MtiRequest
{
    /// <summary>Identity of the radar aircraft in the platform source.</summary>
    public string? PlatformId { get; init; }

    /// <summary>State of the radar, for use without a platform source.</summary>
    public PlatformState? Radar { get; init; }

    /// <summary>The one kind of target the scan returns.</summary>
    public required TargetType Type { get; init; }

    /// <summary>Sector and beam width.</summary>
    public required Scan Scan { get; init; }

    /// <summary>Time of the scan; else the time of the given state, or now for an aircraft identity.</summary>
    public DateTimeOffset? Time { get; init; }

    /// <summary>Seed of detection and measurement errors. It does not change what exists.</summary>
    public ulong MeasurementSeed { get; init; }
}

/// <summary>How well one kind of target is measured. All values are synthetic.</summary>
/// <param name="DetectionProbability">Chance that a target that can be seen gives a plot.</param>
/// <param name="RangeErrorMetres">Standard deviation of the slant range.</param>
/// <param name="AzimuthErrorInBeams">Standard deviation of the azimuth, in beam widths.</param>
/// <param name="MinimumSpeedMetresPerSecond">
/// Smallest speed along the line of sight, approaching or receding, that gives a plot.
/// </param>
public sealed record MtiProfile(
    double DetectionProbability, double RangeErrorMetres, double AzimuthErrorInBeams,
    double MinimumSpeedMetresPerSecond);

/// <summary>Options of the MTI radar.</summary>
public sealed record MtiOptions
{
    /// <summary>Profile for air targets.</summary>
    public MtiProfile Air { get; init; } = new(0.9, 50, 0.1, 20);

    /// <summary>Profile for ground targets.</summary>
    public MtiProfile Ground { get; init; } = new(0.9, 10, 0.1, 2);

    /// <summary>Profile for maritime targets.</summary>
    public MtiProfile Maritime { get; init; } = new(0.9, 30, 0.1, 1);

    /// <summary>Name and version of the profiles, as the product states it; change it with the profiles.</summary>
    public string ProfileName { get; init; } = "mti/1";

    /// <summary>The time of a request that names an aircraft and gives no time.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>
    /// Mean number of false plots in one scan; 0 gives none. Those that would lie outside the scanned sector or the region, or
    /// nearer than the radar is above their height, are left out. So a scan can have fewer than the mean number.
    /// </summary>
    public double FalseAlarmsPerScan { get; init; }

    /// <summary>For debugging: each plot of a real target names it.</summary>
    public bool ExposeTargetIds { get; init; }

    /// <summary>
    /// The farthest range a scan may ask for; beyond it the scan is refused. With a region, the distance to the region's
    /// edge on the ground counts if it is shorter. A target high up inside the region can be farther away than this.
    /// </summary>
    public double MaximumRangeMetres { get; init; } = 1_000_000;

    /// <summary>
    /// The smallest detail asked of the terrain. A scan beyond 2,000 times this asks for a 2,000th of its range.
    /// </summary>
    public double TerrainDetailMetres { get; init; } = 90;

    /// <summary>
    /// Where tracks come from. A tracker with memory belongs to one radar and one kind of target.
    /// </summary>
    public ITrackSource TrackSource { get; init; } = new SimulationTracks();
}

/// <summary>A measurement.</summary>
public sealed record Plot
{
    /// <summary>Time of the scan.</summary>
    public required DateTimeOffset Time { get; init; }

    /// <summary>Distance from the radar.</summary>
    public required double SlantRangeMetres { get; init; }

    /// <summary>Direction from true north, clockwise.</summary>
    public required double AzimuthDegrees { get; init; }

    /// <summary>Angle above the radar's level.</summary>
    public required double ElevationDegrees { get; init; }

    /// <summary>Speed along the line of sight, positive when approaching; the radar's own motion is taken out.</summary>
    public required double LineOfSightSpeedMetresPerSecond { get; init; }

    /// <summary>Position calculated from the measurement.</summary>
    public required GeoPosition Position { get; init; }

    /// <summary>Standard deviation of the range.</summary>
    public required double RangeErrorMetres { get; init; }

    /// <summary>Standard deviation of the azimuth.</summary>
    public required double AzimuthErrorDegrees { get; init; }

    /// <summary>The true target, only with <see cref="MtiOptions.ExposeTargetIds"/>.</summary>
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    public ulong? TargetId { get; init; }
}

/// <summary>Where a track comes from.</summary>
public enum TrackOrigin
{
    /// <summary>From the simulation; exact.</summary>
    Simulation = 1,

    /// <summary>Derived from plots.</summary>
    Tracker = 2,
}

/// <summary>A state over time.</summary>
public sealed record Track
{
    /// <summary>Number, stable while the target exists.</summary>
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    public required ulong Number { get; init; }

    /// <summary>Time of the state.</summary>
    public required DateTimeOffset Time { get; init; }

    /// <summary>Position.</summary>
    public required GeoPosition Position { get; init; }

    /// <summary>Speed over ground.</summary>
    public required double GroundSpeedMetresPerSecond { get; init; }

    /// <summary>Course over ground from true north, clockwise.</summary>
    public required double CourseDegrees { get; init; }

    /// <summary>Climb rate.</summary>
    public required double ClimbMetresPerSecond { get; init; }

    /// <summary>Kind of target.</summary>
    public required TargetType Type { get; init; }

    /// <summary>Where the track comes from.</summary>
    public required TrackOrigin Origin { get; init; }
}

/// <summary>What a track source may use.</summary>
/// <param name="Plots">The plots of the scan.</param>
/// <param name="Scan">Its sector.</param>
/// <param name="Radar">The radar.</param>
/// <param name="Time">Time of the scan.</param>
/// <param name="Targets">The targets that are in the sector and the region and can be seen.</param>
public sealed record TrackContext(
    ImmutableArray<Plot> Plots, Scan Scan, PlatformState Radar, DateTimeOffset Time,
    ImmutableArray<Target> Targets);

/// <summary>Where the tracks of a scan come from.</summary>
public interface ITrackSource
{
    /// <summary>The tracks of one scan.</summary>
    ValueTask<IReadOnlyList<Track>> GetTracksAsync(TrackContext context, CancellationToken ct);
}

/// <summary>Tracks taken from the simulation; the plots play no part.</summary>
public sealed class SimulationTracks : ITrackSource
{
    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<Track>> GetTracksAsync(TrackContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IReadOnlyList<Track>>(
        [
            .. context.Targets.Select(target =>
            {
                TargetState state = target.States[0];
                double east = state.Velocity.EastMetresPerSecond, north = state.Velocity.NorthMetresPerSecond;
                // A target that stands has no direction of motion; the signs of its zeros are all that is left.
                double course = east == 0 && north == 0
                    ? state.HeadingDegrees % 360
                    : Math.Atan2(east, north) * 180 / Math.PI;
                return new Track
                {
                    Number = target.Id,
                    Time = context.Time,
                    Position = state.Position,
                    GroundSpeedMetresPerSecond = Math.Sqrt((east * east) + (north * north)),
                    CourseDegrees = course < 0 ? course + 360 : course,
                    ClimbMetresPerSecond = state.Velocity.UpMetresPerSecond,
                    Type = target.Type,
                    Origin = TrackOrigin.Simulation,
                };
            }),
        ]);
    }
}

/// <summary>The result of one scan.</summary>
public sealed record MtiScan : IRadarProduct
{
    /// <summary>Kind of target of the scan.</summary>
    public required TargetType Type { get; init; }

    /// <summary>The measurements.</summary>
    public required IReadOnlyList<Plot> Plots { get; init; }

    /// <summary>The tracks.</summary>
    public required IReadOnlyList<Track> Tracks { get; init; }

    /// <inheritdoc/>
    public required ProductInfo Info { get; init; }
}
