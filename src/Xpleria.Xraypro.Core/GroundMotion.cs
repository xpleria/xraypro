namespace Xpleria.Xraypro.Core;

/// <summary>
/// How fast a vehicle climbs on the terrain it drives on. A source of vehicles that knows no terrain gives level
/// velocities; every product takes the climb from here, so that all of them show the same vehicle.
/// </summary>
public static class GroundMotion
{
    /// <summary>Greatest climb rate that is taken from terrain, up or down (start value).</summary>
    public const double GreatestClimbMetresPerSecond = 3;

    /// <summary>
    /// How far ahead of a vehicle and behind it the height of the ground is read (start value). Over a shorter way the
    /// roughness of the terrain counts as slope, over a longer one the slope of the road is lost.
    /// </summary>
    public const double ReachMetres = 15;

    /// <summary>
    /// Whether a target gets its climb from the terrain: a moving ground vehicle with <see cref="Target.StandsOnGround"/>
    /// whose source gives no climb, on a road that follows the terrain.
    /// </summary>
    /// <param name="target">The target.</param>
    /// <param name="state">Its state at the time in question.</param>
    public static bool ClimbsWithTerrain(Target target, TargetState state)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(state);
        return target.Type == TargetType.Ground && target.StandsOnGround && !state.RoadLeavesTerrain
            && state.Velocity.UpMetresPerSecond == 0 && SpeedOverGround(state.Velocity) > 0;
    }

    /// <summary>
    /// Whether slopes can be taken from a terrain. They cannot from a surface model, nor from ground estimated from one:
    /// roofs and trees leave steps in it that are steeper than roads.
    /// </summary>
    /// <param name="terrain">The terrain.</param>
    public static bool KnowsSlopes(TerrainResult terrain)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        return terrain.Terrain is GroundGrid && string.IsNullOrEmpty(terrain.Origin.Method);
    }

    /// <summary>
    /// The velocity of a target on a terrain. Only the vertical part can differ from that of the state. It stays as it is
    /// where <see cref="ClimbsWithTerrain"/> or <see cref="KnowsSlopes"/> says no, or where the terrain has no height
    /// ahead of the target or behind it.
    /// </summary>
    /// <param name="terrain">The terrain.</param>
    /// <param name="target">The target.</param>
    /// <param name="state">Its state at the time in question.</param>
    /// <exception cref="InvalidRequestException">The place or the velocity is not usable.</exception>
    public static Velocity VelocityOn(TerrainResult terrain, Target target, TargetState state)
    {
        if (!KnowsSlopes(terrain) || !ClimbsWithTerrain(target, state))
        {
            return state.Velocity;
        }

        Velocity velocity = state.Velocity;
        double speed = SpeedOverGround(velocity);
        GeoPoint at = state.Position.Point;
        LocalPoint place = terrain.Frame.ToLocal(
            new GeoPosition(at.LatitudeDegrees, at.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel));
        LocalVector ahead = terrain.Frame.ToLocalDirection(
            at, new LocalVector(velocity.EastMetresPerSecond / speed, velocity.NorthMetresPerSecond / speed, 0));
        double rise = HeightAt(terrain, place, ahead, ReachMetres) - HeightAt(terrain, place, ahead, -ReachMetres);
        return double.IsNaN(rise)
            ? velocity
            : velocity with
            {
                UpMetresPerSecond = Math.Clamp(
                    speed * rise / (2 * ReachMetres), -GreatestClimbMetresPerSecond, GreatestClimbMetresPerSecond),
            };
    }

    private static double SpeedOverGround(Velocity velocity) => Math.Sqrt(
        (velocity.EastMetresPerSecond * velocity.EastMetresPerSecond)
        + (velocity.NorthMetresPerSecond * velocity.NorthMetresPerSecond));

    // Above sea level, not above the plane of the frame: far from its origin level ground slopes against that plane.
    private static double HeightAt(TerrainResult terrain, LocalPoint place, LocalVector ahead, double metres)
    {
        double east = place.EastMetres + (metres * ahead.East), north = place.NorthMetres + (metres * ahead.North);
        double up = Up(terrain.Terrain, east, north);
        return double.IsNaN(up) ? up : terrain.Frame.ToGeographic(new LocalPoint(east, north, up)).HeightMetres;
    }

    // Between the four corners around a place; NaN beside the grid, and in a cell with a corner without data.
    private static double Up(TerrainGrid terrain, double east, double north)
    {
        TerrainLayout layout = terrain.Layout;
        double x = (east - layout.WestMetres) / layout.SpacingMetres;
        double y = (north - layout.SouthMetres) / layout.SpacingMetres;
        if (!(x >= 0 && y >= 0 && x <= layout.Columns - 1 && y <= layout.Rows - 1))
        {
            return double.NaN;
        }

        int column = Math.Min((int)x, layout.Columns - 2), row = Math.Min((int)y, layout.Rows - 2);
        ReadOnlySpan<float> heights = terrain.Heights.Span;
        int at = (row * layout.Columns) + column;
        (double across, double up) = (x - column, y - row);
        (double southWest, double southEast) = (heights[at], heights[at + 1]);
        (double northWest, double northEast) = (heights[at + layout.Columns], heights[at + layout.Columns + 1]);
        double south = southWest + (across * (southEast - southWest));
        return south + (up * (northWest + (across * (northEast - northWest)) - south));
    }
}
