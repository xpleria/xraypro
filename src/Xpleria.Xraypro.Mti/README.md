# Xpleria.Xraypro.Mti

[//]: # (
classification: [ATTN-PUBLIC]
)

Moving targets as an airborne radar reports them: air, ground or maritime. It returns plots (single measurements with errors) and tracks (each target with its position, speed and course).

**The tracks come straight from the simulation and are exact.** If you want a tracker that works from the plots, bring your own.

It is one module of [Xraypro](https://github.com/xpleria/xraypro), a C# library that simulates the products of an airborne radar.

## Install

```text
dotnet add package Xpleria.Xraypro.Mti
```

It runs on .NET 8 and .NET 10, on Windows and Linux.

## Example

The example takes its targets and its aircraft from the package `Xpleria.Xraypro.World`, so install that as well. It needs no data files:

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

Your own targets work too: implement `ITargetSource`. With terrain, for example from `Xpleria.Xraypro.Geo`, hills hide targets.

## More

- [Guide to this module](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/50-mti.md) and [all pages of the guide](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/00-user-guide-index.md)
- [Known limits](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/90-known-limits.md)
- [Changes](https://github.com/xpleria/xraypro/blob/v0.2.1/CHANGELOG.md)
- Questions and faults: [issues on GitHub](https://github.com/xpleria/xraypro/issues)

**It is not a measuring instrument.** Echo strengths, targets and weather are invented. Do not use the results for navigation, safety or the design of a radar.

Licence: [MIT](https://github.com/xpleria/xraypro/blob/v0.2.1/LICENSE).
