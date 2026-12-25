using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.World.Flight;

namespace Xpleria.Xraypro.World;

/// <summary>Where an aircraft is at any time.</summary>
/// <remarks>Implementations must be safe to call from several threads and give the same answer for the same time.</remarks>
public interface ITrajectory
{
    /// <summary>Position, velocity and heading at a time.</summary>
    PlatformState At(DateTimeOffset time);
}

/// <summary>A radar aircraft and the region around it.</summary>
/// <param name="Id">Identity under which requests name the aircraft.</param>
/// <param name="Trajectory">Where it flies.</param>
/// <param name="RegionRadiusMetres">Radius of the region, a distance on the ground from the point below the aircraft.</param>
public sealed record RadarPlatform(string Id, ITrajectory Trajectory, double RegionRadiusMetres);

/// <summary>
/// A level racetrack at a constant speed: two straight legs joined by right-hand half circles. The heading
/// is the direction of flight.
/// </summary>
/// <remarks>
/// The path is laid out in a plane around its centre. Across the direction to the centre the plane stretches
/// distances, by up to 0.4 % at 1,000 km, and there the aircraft moves that much faster or slower over the
/// ground than it reports. Radii, legs and waypoints are limited to 1,000 km; a longer route needs an
/// <see cref="ITrajectory"/> of its own.
/// </remarks>
public sealed class RacetrackTrajectory : ITrajectory
{
    private readonly FlightPath _path;
    private readonly double _height;
    private readonly double _speed;
    private readonly DateTimeOffset _start;

    /// <summary>Creates the pattern.</summary>
    /// <param name="centre">Middle of the racetrack.</param>
    /// <param name="heightMetres">Height above mean sea level.</param>
    /// <param name="speedMetresPerSecond">Ground speed.</param>
    /// <param name="legHeadingDegrees">True heading of the leg on which the aircraft starts.</param>
    /// <param name="legLengthMetres">Length of each straight leg.</param>
    /// <param name="turnRadiusMetres">Radius of the half circles.</param>
    /// <param name="start">When the aircraft is in the middle of that leg.</param>
    /// <exception cref="ArgumentException">A value is not finite, or not in its range.</exception>
    public RacetrackTrajectory(
        GeoPoint centre, double heightMetres, double speedMetresPerSecond, double legHeadingDegrees,
        double legLengthMetres, double turnRadiusMetres, DateTimeOffset start)
    {
        Trajectories.Check(centre, heightMetres, speedMetresPerSecond, turnRadiusMetres);
        if (!double.IsFinite(legHeadingDegrees))
        {
            throw new ArgumentException("A finite number is expected.", nameof(legHeadingDegrees));
        }

        if (!(legLengthMetres >= 0 && legLengthMetres <= Trajectories.Farthest))
        {
            throw new ArgumentException("A length from 0 to 1,000 km is expected.", nameof(legLengthMetres));
        }

        _path = FlightPath.Racetrack(centre, legHeadingDegrees, legLengthMetres, turnRadiusMetres);
        (_height, _speed, _start) = (heightMetres, speedMetresPerSecond, start);
    }

    /// <summary>Time for one round.</summary>
    public TimeSpan Period => TimeSpan.FromSeconds(_path.Length / _speed);

    /// <inheritdoc/>
    public PlatformState At(DateTimeOffset time) => Trajectories.State(_path, _height, _speed, _start, time);
}

/// <summary>
/// A level closed loop through waypoints at a constant speed. Each corner is cut by an arc that touches both
/// legs, so the aircraft passes inside its waypoints. The heading is the direction of flight.
/// </summary>
/// <remarks>
/// The path is laid out in a plane around its centre. Across the direction to the centre the plane stretches
/// distances, by up to 0.4 % at 1,000 km, and there the aircraft moves that much faster or slower over the
/// ground than it reports. Radii, legs and waypoints are limited to 1,000 km; a longer route needs an
/// <see cref="ITrajectory"/> of its own.
/// </remarks>
public sealed class WaypointTrajectory : ITrajectory
{
    private readonly FlightPath _path;
    private readonly double _height;
    private readonly double _speed;
    private readonly DateTimeOffset _start;

    /// <summary>Creates the pattern.</summary>
    /// <param name="waypoints">At least three, in the order flown; the last one leads back to the first.</param>
    /// <param name="heightMetres">Height above mean sea level.</param>
    /// <param name="speedMetresPerSecond">Ground speed.</param>
    /// <param name="turnRadiusMetres">Radius of the arcs.</param>
    /// <param name="start">When the aircraft leaves the arc at the first waypoint.</param>
    /// <exception cref="ArgumentException">A value is not in its range, or a leg is too short for its arcs.</exception>
    public WaypointTrajectory(
        IReadOnlyList<GeoPoint> waypoints, double heightMetres, double speedMetresPerSecond,
        double turnRadiusMetres, DateTimeOffset start)
    {
        ArgumentNullException.ThrowIfNull(waypoints);
        if (waypoints.Count < 3)
        {
            throw new ArgumentException("At least three waypoints are expected.", nameof(waypoints));
        }

        GeoPoint centre = waypoints[0];
        Trajectories.Check(centre, heightMetres, speedMetresPerSecond, turnRadiusMetres);
        var corners = new (double East, double North)[waypoints.Count];
        for (int i = 1; i < waypoints.Count; i++)
        {
            GroundPath path = Geodesy.Between(centre, waypoints[i]);
            if (path.DistanceMetres > Trajectories.Farthest)
            {
                throw new ArgumentException("Waypoints within 1,000 km of the first are expected.", nameof(waypoints));
            }

            (double sin, double cos) = Trigonometry.SinCos(path.StartAzimuthDegrees * Math.PI / 180);
            corners[i] = (path.DistanceMetres * sin, path.DistanceMetres * cos);
        }

        _path = FlightPath.Rounded(centre, corners, turnRadiusMetres) ?? throw new ArgumentException(
            "A leg is too short for the arcs at its ends, or the route turns back on itself.", nameof(waypoints));
        (_height, _speed, _start) = (heightMetres, speedMetresPerSecond, start);
    }

    /// <summary>Time for one round.</summary>
    public TimeSpan Period => TimeSpan.FromSeconds(_path.Length / _speed);

    /// <inheritdoc/>
    public PlatformState At(DateTimeOffset time) => Trajectories.State(_path, _height, _speed, _start, time);
}

internal static class Trajectories
{
    public const double Farthest = 1_000_000;

    public static void Check(GeoPoint centre, double height, double speed, double radius)
    {
        if (!(centre.LatitudeDegrees >= -90 && centre.LatitudeDegrees <= 90) || !double.IsFinite(centre.LongitudeDegrees))
        {
            throw new ArgumentException("A latitude from -90 to 90 and a finite longitude are expected.", nameof(centre));
        }

        if (!double.IsFinite(height))
        {
            throw new ArgumentException("A finite height is expected.", nameof(height));
        }

        if (!(speed > 0 && double.IsFinite(speed)))
        {
            throw new ArgumentException("A speed above 0 is expected.", nameof(speed));
        }

        if (!(radius > 0 && radius <= Farthest))
        {
            throw new ArgumentException("A radius above 0 and up to 1,000 km is expected.", nameof(radius));
        }
    }

    public static PlatformState State(
        FlightPath path, double height, double speed, DateTimeOffset start, DateTimeOffset time)
    {
        PathPoint at = path.At(speed * (time - start).TotalSeconds);
        (double sin, double cos) = Trigonometry.SinCos(at.HeadingDegrees * Math.PI / 180);
        return new PlatformState(
            new GeoPosition(at.Point.LatitudeDegrees, at.Point.LongitudeDegrees, height, VerticalReference.MeanSeaLevel),
            new Velocity(speed * sin, speed * cos, 0),
            at.HeadingDegrees,
            time);
    }
}
