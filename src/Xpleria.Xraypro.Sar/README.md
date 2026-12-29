# Xpleria.Xraypro.Sar

[//]: # (
classification: [ATTN-PUBLIC]
)

Synthetic aperture radar (SAR) images of a scene, with shadows, moving vehicles and the grain of a real radar image, and a PNG writer.

It is one module of [Xraypro](https://github.com/xpleria/xraypro), a C# library that simulates the products of an airborne radar.

## Install

```text
dotnet add package Xpleria.Xraypro.Sar
```

It runs on .NET 8 and .NET 10, on Windows and Linux.

## Example

This makes a first image without any data files: one building on level ground, seen by a radar 10 km to the west.

```csharp
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Output;

// Level ground of 2 x 2 km around a place, with one building of 20 x 20 m, 15 m high.
var place = new GeoPoint(50, 9);
var parts = new SceneParts
{
    Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)),
    Terrain = GroundGrid.Create(new TerrainLayout(-1000, -1000, 1000, 3, 3), new float[9], new VerticalDatum("example")),
    Credits = CreditSet.None,
};
parts.Solids.Add(new Solid
{
    Outline = [new(-10, -10), new(10, -10), new(10, 10), new(-10, 10)],
    BaseUpMetres = 0,
    TopUpMetres = Assumed(15f),
    Roof = Assumed(RoofShape.Flat),
    RoofHeightMetres = Assumed(0f),
});
var imager = new SarImager(new FixedSceneSource(Scene.Create(parts)));

// The radar is 10 km to the west, 3 km high.
GeoPoint below = Geodesy.From(place, 270, 10_000).Point;
var radar = new PlatformState(
    new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
    null, null, new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

// An image of 200 x 200 m with pixels of 0.5 m.
Resolved<SarArea> area = await imager.ResolveAsync(
    new SarInputs { CentrePoint = place, SwathWidthMetres = 200 }, radar);
SarImage image = await imager.RenderAsync(new SarRequest { Area = area.Value, PixelSpacingMetres = 0.5 });

await using FileStream file = File.Create("first-image.png");
await PngWriter.WriteAsync(image, file);

// Every value says where it comes from; these are made up.
static Sourced<T> Assumed<T>(T value) => new(value, ValueOrigin.Estimated, "example", "example", null);
```

It writes `first-image.png` with 400 x 400 pixels. The bright line is the wall that faces the radar; the dark strip to the right of the building is its shadow. For images of real places, take the scene from `Xpleria.Xraypro.Geo`.

## More

- [Guide to this module](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/70-sar.md) and [all pages of the guide](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/00-user-guide-index.md)
- [Known limits](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/90-known-limits.md)
- [Changes](https://github.com/xpleria/xraypro/blob/v0.2.1/CHANGELOG.md)
- Questions and faults: [issues on GitHub](https://github.com/xpleria/xraypro/issues)

**It is not a measuring instrument.** Echo strengths, targets and weather are invented. Do not use the results for navigation, safety or the design of a radar.

Licence: [MIT](https://github.com/xpleria/xraypro/blob/v0.2.1/LICENSE). This module uses the package LibTessDotNet; its licence is in `THIRD-PARTY-NOTICES.md` in this package.
