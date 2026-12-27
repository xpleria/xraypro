# World: aircraft, targets and parked cars

classification: [ATTN-PUBLIC]

- **Scope:** How do I simulate radar aircraft, targets and parked cars?
- **Keywords:** World, RadarWorld, simulation, seed, racetrack, waypoints, air targets, ground targets, maritime targets, trees, parked cars
- **Status:** current
- **Updated:** 2026-12-27
- **Sources:** `src/Xpleria.Xraypro.World/RadarWorld.cs`, `src/Xpleria.Xraypro.World/WorldOptions.cs`, `src/Xpleria.Xraypro.World/Trajectories.cs`

`World` simulates what moves and what the map leaves out: radar aircraft, air, ground and maritime targets, trees and parked cars.

**Nothing runs in the background.** The state at any time is calculated from the seed and the time. You can ask for any moment, in any order, and get the same answer again.

## Example

```csharp
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.World;

// One radar aircraft on a racetrack: 60 km legs, first to the east, 8 km high, 150 m/s.
var start = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
var world = new RadarWorld(new WorldOptions { Seed = 1 });
world.AddOrUpdate(new RadarPlatform(
    "radar-1",
    new RacetrackTrajectory(
        centre: new GeoPoint(47.6, 9.4), heightMetres: 8000, speedMetresPerSecond: 150, legHeadingDegrees: 90,
        legLengthMetres: 60_000, turnRadiusMetres: 10_000, start: start),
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
```

The aircraft starts in the middle of its leg. After 90 km it has flown the half circle and is on the way back.

## Options you need

- **`Seed`:** another seed gives other targets.
- **The map,** the second argument of `RadarWorld`. Ground targets, vessels, trees and parked cars need it, because they follow roads, water and car parks. Air targets do not.
- **`AirTargetsPerSquareKilometre`, `GroundTargetsPerSquareKilometre`, `MaritimeTargetsPerSquareKilometre`:** how busy it is. The defaults are 0.0005, 0.05 and 0.01.
- **`RouteTimeout`:** how long a request may work on routes, 30 s by default.

A radar aircraft flies a `RacetrackTrajectory` or a `WaypointTrajectory`, or your own `ITrajectory`. If your program knows where its aircraft are, you do not need `RadarWorld` for them: pass a `PlatformState` with each request.

## Heights and climb

The world knows no terrain. Its ground targets have the height 0, a level velocity and `StandsOnGround`; `Sar` and `Mti` put them on the terrain and take their climb from it. **For targets of your own** there are three ways:

- `StandsOnGround` and a vertical speed of 0: the same treatment. Set `TargetState.RoadLeavesTerrain` where the road is on a bridge or in a tunnel, or within 20 m of one; the target then counts as driving level.
- `StandsOnGround` and a vertical speed of your own: the target is put on the terrain and keeps your speed.
- Without `StandsOnGround`: height and speed stay as you give them.

`GroundMotion.VelocityOn` gives you the velocity that the products use.

## Known limits

- **All numbers are invented** for a plausible picture. They are no traffic statistics, and defaults can change between versions.
- **The first request for ground or maritime targets in a new area is slow,** because their routes are built then. If it exceeds `RouteTimeout`, it fails with `MayRetry`, and the next attempt goes on from there. See [Ask again](80-web-backend.md#ask-again).
- A racetrack takes a leg and a turn radius of up to 1,000 km each, so it can reach 1,500 km from its centre. Waypoints must lie within 1,000 km of the first one.
