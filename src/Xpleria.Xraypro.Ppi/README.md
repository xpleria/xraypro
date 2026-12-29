# Xpleria.Xraypro.Ppi

[//]: # (
classification: [ATTN-PUBLIC]
)

The ground around an aircraft as a rotating radar sees it (PPI, plan position indicator). It returns spokes, one for each direction of the beam, divided along their length into blocks. Terrain and buildings hide what lies behind them.

It is one module of [Xraypro](https://github.com/xpleria/xraypro), a C# library that simulates the products of an airborne radar.

## Install

```text
dotnet add package Xpleria.Xraypro.Ppi
```

It runs on .NET 8 and .NET 10, on Windows and Linux.

## Example

The example needs no data files: level ground, one building, and a radar 200 m above the centre.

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

Where the data does not reach, a 0 can also mean that the block was not measured: `Spoke.States` tells the two apart.

For real places, take the scene from `Xpleria.Xraypro.Geo`.

## More

- [Guide to this module](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/60-ppi.md) and [all pages of the guide](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/00-user-guide-index.md)
- [Known limits](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/90-known-limits.md)
- [Changes](https://github.com/xpleria/xraypro/blob/v0.2.1/CHANGELOG.md)
- Questions and faults: [issues on GitHub](https://github.com/xpleria/xraypro/issues)

**It is not a measuring instrument.** Echo strengths, targets and weather are invented. Do not use the results for navigation, safety or the design of a radar.

Licence: [MIT](https://github.com/xpleria/xraypro/blob/v0.2.1/LICENSE).
