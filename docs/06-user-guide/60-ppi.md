# Ppi: the ground as a rotating radar sees it

classification: [ATTN-PUBLIC]

- **Scope:** How do I get the ground picture of a rotating radar?
- **Keywords:** Ppi, PPI, PpiRadar, spokes, blocks, beam width, slant range, shadow, coastline, built-up area, credits, notices
- **Status:** current
- **Updated:** 2026-12-23
- **Sources:** `src/Xpleria.Xraypro.Ppi/PpiRadar.cs`, `src/Xpleria.Xraypro.Ppi/PpiTypes.cs`

`Ppi` scans the ground around an aircraft. The result is spokes, one per beam, divided along their length into blocks. A block says how strong the echo from there is. Terrain and buildings hide what lies behind them.

## Example

No data files: level ground, one building, and a radar 200 m above the centre.

```csharp
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Ppi;

// Level ground of 3 x 3 km, with one building of 20 x 20 m, 15 m high, 500 m east of the centre.
var parts = new SceneParts
{
    Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)),
    Terrain = GroundGrid.Create(new TerrainLayout(-1500, -1500, 1500, 3, 3), new float[9], new VerticalDatum("example")),
    Credits = CreditSet.None,
};
parts.Solids.Add(new Solid
{
    Outline = [new(500, -10), new(520, -10), new(520, 10), new(500, 10)],
    BaseUpMetres = 0,
    TopUpMetres = Assumed(15f),
    Roof = Assumed(RoofShape.Flat),
    RoofHeightMetres = Assumed(0f),
});
var ground = new PpiRadar(new FixedSceneSource(Scene.Create(parts)));

// The radar is 200 m above the centre. The centre of a fixed scene must be the point below the radar.
var radar = new PlatformState(
    new GeoPosition(50, 9, 200, VerticalReference.MeanSeaLevel),
    null, null, new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

// A full circle with a beam 1 degree wide, out to 1 km along the line of sight, in blocks of 10 m.
SpokeSet spokes = await ground.ScanAsync(new PpiRequest
{
    Radar = radar,
    // The beam of TallBeam reaches from straight down (-90 degrees) to 10 degrees above the horizontal.
    Scan = PpiRequest.TallBeam(
        centreAzimuthDegrees: 0, azimuthOpeningDegrees: 360, beamWidthDegrees: 1,
        minimumRangeMetres: 0, maximumRangeMetres: 1_000),
    BlockLengthMetres = 10,
});

// The beam that points east. A value of 0 means no echo.
Spoke east = spokes.Spokes.MinBy(spoke => Math.Abs(spoke.AzimuthDegrees - 90))!;
var hidden = new List<double>();
for (int i = 0; i < east.Blocks.Length; i++)
{
    // From the distance along the line of sight to the distance on level ground.
    double slant = east.StartRangeMetres + ((i + 0.5) * east.BlockLengthMetres);
    if (slant <= 200)
    {
        continue; // Nearer than the ground below.
    }

    double onGround = Math.Sqrt((slant * slant) - (200 * 200));
    if (east.Blocks.Span[i] == 0)
    {
        hidden.Add(onGround);
    }
}

Console.WriteLine($"no echo in {hidden.Count} blocks, from {hidden.Min():0} to {hidden.Max():0} m on the ground: the shadow");

// Every value says where it comes from; these are made up.
static Sourced<T> Assumed<T>(T value) => new(value, ValueOrigin.Estimated, "example", "example", null);
```

The blocks just behind the building are 0: its shadow. It ends about 562 m from the centre, where the line from the radar over the far edge of the roof meets the ground.

For a real place, give `PpiRadar` a [`GeoSceneSource`](20-geo.md) instead of the fixed scene. It loads the ground below the radar by itself, and `PlatformId` finds the aircraft in a [`RadarWorld`](30-world.md), as in [the web example](80-web-backend.md#create-once-keep).

## Range on the ground

- **Ranges are slant ranges,** straight from the radar, both in the request and in `StartRangeMetres` and `BlockLengthMetres`.
- **On level ground** at a height `h` below the radar, a slant range `s` lies `sqrt(s*s - h*h)` from the point below. Blocks with `s` below `h` are nearer than any ground.
- **To cover a wanted distance `g` on the ground,** ask for a range of `sqrt(g*g + h*h)`.
- **The point below the aircraft** is the centre of the picture. Azimuths are from true north, clockwise.

## Blocks and beam width

- **A value** is 0 (no echo: hidden, or nothing there) or 1 to 1023, a logarithmic scale from -40 to 0 dB of the library's own. It is not calibrated.
- **`States`** says whether a block was measured; null means all were. `NotObserved`: the terrain has no height there. `OutsideCoverage`: beyond the aircraft's region or the loaded terrain.
- **`BlockLengthMetres`** is 50 if you give none. Shorter blocks show more and cost more.
- **The beam width** of the `Scan` is its width sideways: 360 degrees with 1 degree give 360 spokes. At 50 km a beam of 1 degree is about 870 m across.
- **Up and down** one beam covers the whole elevation of the sector. `PpiRequest.TallBeam` makes the usual one, from straight down to 10 degrees above level.

## Water, coasts and towns

- **Water** of the map, and the sea inside its coast lines, echoes very weakly and looks dark.
- **Blocks of 30 m and longer** (the default is longer) make a wide picture. It leaves out the roads, railways, bridges, trees and cars of the map. On a ground model, built-up land arrives as areas with one assumed height of 5 m, not as single buildings, and buildings outside mapped built-up land are missing. A surface model is taken as it is, with all buildings in it.
- **A wide picture over real data takes long:** first picture 26 s, the same again 16 s, at most 2.2 GB of memory (full circle to 50 km, blocks of 50 m, real data, Intel Core i7-12700K, Windows 11, shared with other work, measured 2026-12-23). Sorting the map comes once on top. A radar that has moved needs the time of a repeat or more, because the scene is built anew for each place.
- **Shorter blocks** load each building and road; from a surface model the ground is estimated first.
- **`PpiOptions.WideBlockLengthMetres`** moves that limit. **`Strength`** replaces the table of echo strengths.

## Credits and notices

`spokes.Info.Credits.ToDisplayText()` is the line to show with the picture. `spokes.Info.Notices` says what was assumed or missing; test the `Code`:

| Code | Meaning |
| --- | --- |
| `input.defaulted` | No block length was given |
| `range.clipped-to-region` | The range was cut at the edge of the aircraft's region |
| `ppi.terrain-gaps` | The terrain has no height in places; nothing is hidden there |
| `ppi.terrain` | Which terrain was used |

The scene adds its own, for example about estimated heights.

## Errors and limits

- **`DataUnavailableException`:** no terrain covers the sector.
- **`RequestTooLargeException`:** by default at most 3,600 spokes, 10 million blocks and 1,000 km. Where that is known, `FittingBlockLengthMetres` or `FittingBeamWidthDegrees` say what would fit. For too great a range both are empty, and only the message names the limit.
- More in [Known limits](90-known-limits.md).
