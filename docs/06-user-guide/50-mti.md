# Mti: plots and tracks of moving targets

classification: [ATTN-PUBLIC]

- **Scope:** How do I get plots and tracks of moving targets?
- **Keywords:** Mti, MTI, GMTI, plots, tracks, air, ground, maritime, visibility, terrain, tracker, false alarms
- **Status:** current
- **Updated:** 2026-12-23
- **Sources:** `src/Xpleria.Xraypro.Mti/MtiRadar.cs`, `src/Xpleria.Xraypro.Mti/MtiTypes.cs`

`Mti` reports moving targets of one kind: air, ground or maritime.

- **A plot** is a measurement: distance, direction and speed along the line of sight, with errors.
- **A track** is a target over time: a number that stays the same, position, speed and course. Today's tracks come straight from the simulation and are exact; `Origin` says so.

## Example

```csharp
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.World;

var start = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
var world = new RadarWorld(new WorldOptions { Seed = 1 });
world.AddOrUpdate(new RadarPlatform(
    "radar-1",
    new RacetrackTrajectory(new GeoPoint(47.6, 9.4), 8000, 150, 90, 60_000, 10_000, start),
    RegionRadiusMetres: 200_000));

// The world gives both the targets and the radar aircraft.
var radar = new MtiRadar(world, world);
MtiScan result = await radar.ScanAsync(new MtiRequest
{
    PlatformId = "radar-1",
    Type = TargetType.Air,
    Scan = Scan.Create(new Sector(0, 360, 0, 60, 0, 200_000), 2),
    Time = start,
    MeasurementSeed = 7,
});

foreach (Plot plot in result.Plots)
{
    Console.WriteLine($"{plot.AzimuthDegrees:0.0} degrees, {plot.SlantRangeMetres:0} m, {plot.LineOfSightSpeedMetresPerSecond:0} m/s");
}
```

Ask for one kind at a time. `Type` has no default.

## Options you need

- **Terrain,** the third argument of `MtiRadar`: a scene source such as [`GeoSceneSource`](20-geo.md). With it, hills hide targets, and ground targets stand on the ground. Without it only the horizon hides them, and ground targets lie at height 0. Notices say so.
- **`MeasurementSeed`** changes the errors and which targets are missed, not the targets.
- **`Air`, `Ground`, `Maritime`:** how well each kind is measured. If you change one, change `ProfileName` too, because it is written into the product.
- **`FalseAlarmsPerScan`:** mean number of false plots, 0 by default.
- **`TrackSource`:** the place for a tracker of your own.

The defaults:

| | Air | Ground | Maritime |
| --- | --- | --- | --- |
| Chance of detection | 0.9 | 0.9 | 0.9 |
| Error in distance (standard deviation) | 50 m | 10 m | 30 m |
| Error in direction (standard deviation) | 0.1 beam widths | 0.1 beam widths | 0.1 beam widths |
| Slowest target, along the line of sight | 20 m/s | 2 m/s | 1 m/s |

## Known limits

- **A target can have a track and no plot,** for example if it crosses the line of sight and so does not come closer or move away.
- A scan is one moment. The turning of the antenna is not simulated.
- The elevation angle of a plot has no error.
- With `GeoSceneSource`, one elevation source must cover the whole sector out to its range. If none does, the scan is refused.
- The first scan for ground or maritime targets in a wide area can be refused once. See [Ask again](80-web-backend.md#ask-again).
- The module contains no tracker.
