# Mti: plots and tracks of moving targets

classification: [ATTN-PUBLIC]

- **Scope:** How do I get plots and tracks of moving targets?
- **Keywords:** Mti, MTI, GMTI, plots, tracks, air, ground, maritime, visibility, terrain, tracker, false alarms
- **Status:** current
- **Updated:** 2026-12-27
- **Sources:** `src/Xpleria.Xraypro.Mti/MtiRadar.cs`, `src/Xpleria.Xraypro.Mti/MtiTypes.cs`

`Mti` reports moving targets of one kind: air, ground or maritime.

- **A plot** is a measurement: distance, azimuth, elevation angle and speed along the line of sight. Distance and azimuth have errors; speed and elevation angle are exact. The speed is positive when the target comes closer and negative when it moves away (`-65 m/s`: away at 65 m/s); the radar's own motion is taken out.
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
    new RacetrackTrajectory(
        centre: new GeoPoint(47.6, 9.4), heightMetres: 8000, speedMetresPerSecond: 150, legHeadingDegrees: 90,
        legLengthMetres: 60_000, turnRadiusMetres: 10_000, start: start),
    RegionRadiusMetres: 200_000));

// The world gives both the targets and the radar aircraft.
var radar = new MtiRadar(world, world);
MtiScan result = await radar.ScanAsync(new MtiRequest
{
    PlatformId = "radar-1",
    Type = TargetType.Air,
    // A full circle; in elevation from 30 degrees below the horizontal to 30 above it (up counts positive).
    Scan = Scan.Create(new Sector(
        CentreAzimuthDegrees: 0, AzimuthOpeningDegrees: 360,
        CentreElevationDegrees: 0, ElevationOpeningDegrees: 60,
        MinimumRangeMetres: 0, MaximumRangeMetres: 200_000), 2),
    Time = start,
    MeasurementSeed = 7,
});

foreach (Plot plot in result.Plots)
{
    Console.WriteLine($"{plot.AzimuthDegrees:0.0} degrees, {plot.SlantRangeMetres:0} m, {plot.LineOfSightSpeedMetresPerSecond:0} m/s");
}

// The first few tracks: the targets themselves, where they really are at that time.
foreach (Track track in result.Tracks.Take(5))
{
    Console.WriteLine($"track {track.Number}: {track.Position.HeightMetres:0} m high, {track.GroundSpeedMetresPerSecond:0} m/s on course {track.CourseDegrees:0}");
}
```

Ask for one kind at a time. `Type` has no default.

## Options you need

- **Terrain,** the third argument of `MtiRadar`: a scene source such as [`GeoSceneSource`](20-geo.md). With it, hills hide targets, and ground targets stand on the ground. Without it only the horizon hides them, and ground targets lie at height 0. Notices say so.
- **`MeasurementSeed`** changes the errors and which targets are missed, not the targets.
- **`Air`, `Ground`, `Maritime`:** how well each kind is measured. If you change one, change `ProfileName` too, because it is written into the product.
- **`FalseAlarmsPerScan`:** mean number of false plots, 0 by default. Those that would lie outside the sector or the region, or nearer than the radar is high, are left out. So a scan can have fewer than the mean number.
- **`TrackSource`:** the place for a tracker of your own. A tracker with memory belongs to one radar and one kind of target, so it needs an `MtiRadar` for each such pair. One `MtiRadar` for all requests would mix the tracks of several aircraft.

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
- The speed and the elevation angle of a plot have no error.
- **The climb of a ground target is known only on a ground model.** There the library takes it from the terrain 15 m ahead of the target and 15 m behind it, at most 3 m/s. `MtiRadar` uses one source for its whole sector, and for a wide sector that is usually a surface model. Then every ground target counts as driving level, unless its source gives a climb of its own, and the notice is `mti.climb-unknown`. At 14 m/s on a slope of 5 percent the climb is 0.7 m/s; the part of it along the line of sight is then missing, the more the steeper the radar looks down. Without terrain, close to bridges and tunnels, and beside gaps in the terrain it is missing too. Version `0.1.0` has no climb at all. A [radar image](70-sar.md#limits-of-moving-vehicles) follows the same rule, but can have a ground model where the scan has none.
- With `GeoSceneSource`, one elevation source must cover the whole sector out to its range. If none does, the scan is refused.
- The first scan for ground or maritime targets in a wide area can be refused once. See [Ask again](80-web-backend.md#ask-again).
- The module contains no tracker.
