# Weather: rain as the radar sees it

classification: [ATTN-PUBLIC]

- **Scope:** How do I get rain as the radar sees it?
- **Keywords:** Weather, WeatherRadar, WeatherField, IWeatherField, spokes, blocks, precipitation, storm cells
- **Status:** current
- **Updated:** 2026-12-23
- **Sources:** `src/Xpleria.Xraypro.Weather/WeatherTypes.cs`, `src/Xpleria.Xraypro.Weather/WeatherRadar.cs`, `src/Xpleria.Xraypro.Weather/WeatherField.cs`, `src/Xpleria.Xraypro.Core/Products.cs`

`Weather` scans a sector and returns rain in spokes. A spoke is one beam, divided along its length into blocks. It needs no map and no elevation data.

## Example

```csharp
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Weather;

var radar = new PlatformState(
    new GeoPosition(47.6, 9.4, 5000, VerticalReference.MeanSeaLevel),
    null, null, new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

// A full circle, level, out to 150 km, with a beam of 2 x 2 degrees.
Scan scan = Scan.Create(new Sector(0, 360, 0, 2, 0, 150_000), 2);
var weather = new WeatherRadar(new WeatherField(new WeatherFieldOptions { Seed = 1 }));
SpokeSet spokes = await weather.ScanAsync(
    new WeatherRequest { Radar = radar, Scan = scan, BlockLengthMetres = 500 });

// Every block with rain: direction, distance of its near edge, and value.
int wet = 0;
foreach (Spoke spoke in spokes.Spokes)
{
    for (int i = 0; i < spoke.Blocks.Length; i++)
    {
        if (spoke.Blocks.Span[i] > 0)
        {
            wet++;
            double range = spoke.StartRangeMetres + (i * spoke.BlockLengthMetres);
            Console.WriteLine($"{spoke.AzimuthDegrees:0} degrees, {range:0} m: {spoke.Blocks.Span[i]}");
        }
    }
}
```

## Reading the result

- **A value goes from 0 (no rain) to 1023.** It is a scale of the library's own, neither mm/h nor dBZ.
- **`States` says whether a block was measured.** Null means all were. `NotObserved` lies below the Earth's surface or where the field knows nothing; `OutsideCoverage` lies beyond the aircraft's region. The value alone does not tell "no rain" from "not measured".
- **Block `i` begins at** `StartRangeMetres + i * BlockLengthMetres`, as slant range.
- **Spokes run clockwise.** If the sector is taller than the beam, there are several rows, from low to high.

## Options you need

- **The beam width in the `Scan`** sets the number of spokes: 360 degrees with a beam of 2 degrees give 180.
- **`BlockLengthMetres`,** 250 m if you give none.
- **`WeatherFieldOptions.Seed`** chooses the weather. For recorded weather, write your own `IWeatherField`: it returns an intensity from 0 to 1 for a place and a time.
- **`MaximumSpokes` and `MaximumBlocks`:** 3,600 spokes and 10 million blocks for one request.

## Known limits

- Mountains do not block the beam, and rain does not weaken it for what lies behind.
- The weather is invented: storm cells that live up to an hour, and wide rain areas, all drifting with one wind.
