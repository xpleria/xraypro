using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.World;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

internal static class WorldExample
{
    public static async Task<(PlatformState State, SourceResult<Target> Aircraft)> RunAsync()
    {
        #region example
        // One radar aircraft on a racetrack: 60 km legs, first to the east, 8 km high, 150 m/s.
        var start = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var world = new RadarWorld(new WorldOptions { Seed = 1 });
        world.AddOrUpdate(new RadarPlatform(
            "radar-1",
            new RacetrackTrajectory(new GeoPoint(47.6, 9.4), 8000, 150, 90, 60_000, 10_000, start),
            RegionRadiusMetres: 200_000));

        // Ten minutes later it is on the other leg and flies west.
        DateTimeOffset time = start.AddMinutes(10);
        PlatformState state = world.GetState("radar-1", time);
        Console.WriteLine($"heading {state.HeadingDegrees:0} degrees");

        // The other aircraft in the area at that time.
        var area = new GeoBounds(46, 7, 49, 12);
        SourceResult<Target> aircraft = await world.GetTargetsAsync(
            new TargetQuery(area, TargetType.Air, [time], null), CancellationToken.None);
        foreach (Target target in aircraft.Items)
        {
            Console.WriteLine($"{target.Id}: {target.States[0].Position.HeightMetres:0} m high");
        }
        #endregion

        return (state, aircraft);
    }
}
