# Xpleria.Xraypro.Core

[//]: # (
classification: [ATTN-PUBLIC]
)

The types that all Xraypro modules share: positions, directions, sectors, scenes, credits and notices. It makes no picture itself.

**You rarely install it yourself:** every other module brings it along.

It is one module of [Xraypro](https://github.com/xpleria/xraypro), a C# library that simulates the products of an airborne radar.

## Install

```text
dotnet add package Xpleria.Xraypro.Core
```

It runs on .NET 8 and .NET 10, on Windows and Linux.

## Example

This turns what a user typed into a scan, which `Weather` and `Mti` take:

```csharp
using Xpleria.Xraypro.Core;

// An aircraft that flies east. Its velocity is not needed here.
var radar = new PlatformState(
    new GeoPosition(47.6, 9.4, 8000, VerticalReference.MeanSeaLevel),
    null, 90, new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

// A sector of 60 degrees, 45 degrees to the left of the nose.
var inputs = new ScanInputs
{
    CentreDirectionDegrees = -45,
    DirectionReference = DirectionReference.AircraftNose,
    SectorAngleDegrees = 60,
    SectorBeamWidthDegrees = 2,
    MaximumRangeMetres = 100_000,
};

// The defaults are used for the elevation, because the inputs do not name one.
Resolved<Scan> scan = RequestConvention.Default.ToScan(inputs, new ScanDefaults(0, 20), radar);
Console.WriteLine($"{scan.Value.SpokeCount} beams around {scan.Value.Sector.CentreAzimuthDegrees} degrees");
foreach (Notice notice in scan.Notices)
{
    Console.WriteLine($"{notice.Code}: {notice.Text}");
}
```

The aircraft flies east, so 45 degrees to the left of its nose is north-east: the sector points to 45 degrees.

## More

- [Guide to this module](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/10-core.md) and [all pages of the guide](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/00-user-guide-index.md)
- [Known limits](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/90-known-limits.md)
- [Changes](https://github.com/xpleria/xraypro/blob/v0.2.1/CHANGELOG.md)
- Questions and faults: [issues on GitHub](https://github.com/xpleria/xraypro/issues)

**It is not a measuring instrument.** Echo strengths, targets and weather are invented. Do not use the results for navigation, safety or the design of a radar.

Licence: [MIT](https://github.com/xpleria/xraypro/blob/v0.2.1/LICENSE).
