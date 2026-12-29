# Xpleria.Xraypro.Weather

[//]: # (
classification: [ATTN-PUBLIC]
)

Rain as an airborne radar sees it. It scans a sector and returns spokes, one for each direction of the beam, divided along their length into blocks.

It is one module of [Xraypro](https://github.com/xpleria/xraypro), a C# library that simulates the products of an airborne radar.

## Install

```text
dotnet add package Xpleria.Xraypro.Weather
```

It runs on .NET 8 and .NET 10, on Windows and Linux.

## Example

It needs no map and no elevation data:

```csharp
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Weather;

var radar = new PlatformState(
    new GeoPosition(47.6, 9.4, 5000, VerticalReference.MeanSeaLevel),
    null, null, new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

// A full circle out to 150 km, with a beam of 2 x 2 degrees. Elevation 0 is level; up counts positive.
Scan scan = Scan.Create(new Sector(
    CentreAzimuthDegrees: 0, AzimuthOpeningDegrees: 360,
    CentreElevationDegrees: 0, ElevationOpeningDegrees: 2,
    MinimumRangeMetres: 0, MaximumRangeMetres: 150_000), 2);
var weather = new WeatherRadar(new WeatherField(new WeatherFieldOptions { Seed = 1 }));
SpokeSet spokes = await weather.ScanAsync(
    new WeatherRequest { Radar = radar, Scan = scan, BlockLengthMetres = 500 });

// How many blocks have rain, and the strongest value.
int wet = 0;
int strongest = 0;
foreach (Spoke spoke in spokes.Spokes)
{
    foreach (ushort value in spoke.Blocks.ToArray())
    {
        if (value > 0)
        {
            wet++;
            strongest = Math.Max(strongest, value);
        }
    }
}

Console.WriteLine($"{wet} blocks with rain; the strongest value is {strongest}");
```

A value goes from 0 to 1023; more is heavier rain. It is a scale of the library's own, neither mm/h nor dBZ. A 0 can also mean that the block was not measured: `Spoke.States` tells the two apart.

## More

- [Guide to this module](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/40-weather.md) and [all pages of the guide](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/00-user-guide-index.md)
- [Known limits](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/90-known-limits.md)
- [Changes](https://github.com/xpleria/xraypro/blob/v0.2.1/CHANGELOG.md)
- Questions and faults: [issues on GitHub](https://github.com/xpleria/xraypro/issues)

**It is not a measuring instrument.** Echo strengths, targets and weather are invented. Do not use the results for navigation, safety or the design of a radar.

Licence: [MIT](https://github.com/xpleria/xraypro/blob/v0.2.1/LICENSE).
