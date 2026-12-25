# Core: positions, scans and products

classification: [ATTN-PUBLIC]

- **Scope:** How do I state a radar, a direction, a sector and an area, and what does every product carry?
- **Keywords:** Core, PlatformState, ScanInputs, SarInputs, true north, aircraft nose, mean sea level, notices, credits, seeds, errors
- **Status:** current
- **Updated:** 2026-12-25
- **Sources:** `src/Xpleria.Xraypro.Core/Inputs.cs`, `src/Xpleria.Xraypro.Core/RequestConvention.cs`, `src/Xpleria.Xraypro.Core/Products.cs`, `src/Xpleria.Xraypro.Core/Credits.cs`, `src/Xpleria.Xraypro.Core/Errors.cs`

`Core` holds the types that all modules share. It makes no picture itself. The other modules bring it along.

## Example

Turn what a user typed into a `Scan`, which weather and MTI take:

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

## Conventions

- **Directions** are in degrees, clockwise. `DirectionReference` says from where: `TrueNorth` or `AircraftNose`. There is no default, and a request without it is refused. `AircraftNose` needs `HeadingDegrees` in the radar's state.
- **Heights** in requests are metres above mean sea level (`VerticalReference.MeanSeaLevel`).
- **Ranges** are slant ranges: straight from the radar to the target, not along the ground.
- **Times** are `DateTimeOffset`.
- **Elevation:** `ToScan` takes the values that `ScanInputs` leaves out from the `ScanDefaults` you pass, and says so in a notice. Each product has its usual ones:

| Defaults | Centre | Opening |
| --- | --- | --- |
| `WeatherRadar.Defaults` | 0 degrees | the beam width |
| `MtiRadar.Defaults` | 0 degrees | 180 degrees |
| `PpiRadar.Defaults` | -40 degrees | 100 degrees |

- **A region** (`RegionRadiusMetres`) is a circle on the ground around the point below the aircraft. A scan ends at its edge; an area of a radar image must lie wholly inside.

## What every product carries

`Info`, a `ProductInfo`, says how the product was made:

- **`Credits`:** who must be named. Show `Info.Credits.ToDisplayText()` with every product.
- **`Notices`:** what was assumed, estimated or missing. A product with notices is valid. Test for the `Code`; the text can change.
- **`Seeds`, `Time`, `Radar`, `LibraryVersion`, `Profiles`, `VerticalDatum`, `BuildingHeights`:** what was used. To make the same product again you also need your request and the same data; `Info` does not hold the request.

## Errors

| Exception | Meaning |
| --- | --- |
| `InvalidRequestException` | The request is incomplete or impossible; `Field` names the input |
| `RequestTooLargeException` | It exceeds a limit; the `Fitting…` properties say what would fit, where that is known |
| `DataUnavailableException` | Data is missing or not ready; `MayRetry` says whether asking again can help |

All derive from `XrayproException`. A cancelled call throws `OperationCanceledException`. Wrong options and flight paths of `World`, `Ppi` and `Mti` throw `ArgumentException`, which is no `XrayproException`; wrong `SarOptions` throw `InvalidRequestException`.

## Known limits

- One image reaches at most 14 km from its anchor, the point it was placed by, to each corner. A side is at most 28 km long. In a series the anchor stays that of the first image, so every further image must lie within 14 km of the first one's point.
- The same inputs give the same product with the same library version and the same data. Another version may give another picture. .NET 8 and .NET 10 gave equal results in a comparison, made on Windows only. Between Windows and Linux results can differ slightly. In one comparison with real data (December 2026) all targets were practically the same, weather and PPI were the same, and 138 of 4 million SAR pixels differed, by 0.0005 dB.
