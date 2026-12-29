# Xpleria.Xraypro.World

[//]: # (
classification: [ATTN-PUBLIC]
)

Simulates what moves around a radar, and what the map leaves out: radar aircraft, air, ground and maritime targets, trees and parked cars.

**Nothing runs in the background.** The state at any time is calculated from the seed and the time. With the same settings, map and flight paths, the same question gets the same answer. A request for ground or maritime targets in a new area can run out of time instead, because their routes are built then. Ask again; the next attempt uses the routes that are already built.

It is one module of [Xraypro](https://github.com/xpleria/xraypro), a C# library that simulates the products of an airborne radar.

## Install

```text
dotnet add package Xpleria.Xraypro.World
```

It runs on .NET 8 and .NET 10, on Windows and Linux.

## Example

Radar aircraft and air targets need no data files:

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

Ground and maritime targets, trees and parked cars follow the map, so they need a map source, for example from `Xpleria.Xraypro.Geo`.

## More

- [Guide to this module](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/30-world.md) and [all pages of the guide](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/00-user-guide-index.md)
- [Known limits](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/90-known-limits.md)
- [Changes](https://github.com/xpleria/xraypro/blob/v0.2.1/CHANGELOG.md)
- Questions and faults: [issues on GitHub](https://github.com/xpleria/xraypro/issues)

**It is not a measuring instrument.** Echo strengths, targets and weather are invented. Do not use the results for navigation, safety or the design of a radar.

Licence: [MIT](https://github.com/xpleria/xraypro/blob/v0.2.1/LICENSE).
