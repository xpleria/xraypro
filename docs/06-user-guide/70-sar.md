# Sar: radar images

classification: [ATTN-PUBLIC]

- **Scope:** How do I make radar images, one or several that match?
- **Keywords:** Sar, SAR, SarImager, image, pixel spacing, looks, resolution, shadow, layover, series, PNG, memory, estimate
- **Status:** current
- **Updated:** 2026-12-26
- **Sources:** `src/Xpleria.Xraypro.Sar/SarImager.cs`, `src/Xpleria.Xraypro.Sar/SarImage.cs`, `src/Xpleria.Xraypro.Sar/Output/PngWriter.cs`

`Sar` makes synthetic aperture radar images of a scene: with shadows, with high things leaning towards the radar, and with the grain of a real image. The scene comes from [Geo](20-geo.md) or, as in the [README](../../README.md), is built by hand.

## Example

Two images side by side that match at the edge:

```csharp
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Output;

// "scenes" is the scene source, "radar" the state of the aircraft, "place" the centre of the image.
CancellationToken ct = CancellationToken.None;
var imager = new SarImager(scenes, options: new SarOptions { MaxDegreeOfParallelism = 4 });
Resolved<SarArea> first = await imager.ResolveAsync(
    new SarInputs { CentrePoint = place, SwathWidthMetres = 100 }, radar, ct);
var request = new SarRequest { Area = first.Value, PixelSpacingMetres = 0.5 };

// Ask what it needs before any work is done. If it is too large, take the finest pixels that fit.
SarEstimate estimate = imager.Estimate(request);
if (estimate.FittingPixelSpacingMetres is double spacing)
{
    request = request with { PixelSpacingMetres = spacing };
}

// Written row by row, so the image is never in memory as a whole.
await using (FileStream file = File.Create("first.png"))
{
    ProductInfo info = await imager.RenderAsync(request, new PngWriter(file), ct);
    Console.WriteLine(info.Credits.ToDisplayText());
}

// The next image, farther from the radar. The series makes both match at the edge.
GeoPoint next = Geodesy.From(place, first.Value.LookDirectionDegrees, 100).Point;
Resolved<SarArea> second = await imager.ResolveAsync(
    new SarInputs { CentrePoint = next, SwathWidthMetres = 100 }, first.Value.Series, ct);
await using (FileStream file = File.Create("second.png"))
{
    await imager.RenderAsync(request with { Area = second.Value }, new PngWriter(file), ct);
}
```

- **`ResolveAsync` places the area** on the ground, and `RenderAsync` makes the image.
- **Place it by a point, a polygon, or a direction and slant range.** A point together with a polygon is refused. A slant range beside one of them is accepted, does not place the image and is only kept as `RequestedSlantRangeMetres`; in a series it is refused. `SwathWidthMetres` is the size across the flight path; the length along it is the same unless you give `AlongTrackLengthMetres`.
- **For a further image, pass the `Series` of the first** instead of the radar. The radar then stands where it was for the first one, and brightness, heights and pixels fit together. A further image must lie within 14 km of the first one's point.
- **For the pixels in memory,** call `RenderAsync(request)` without a sink. It returns a `SarImage` with intensities and a mask.

## Options you need

- **`PixelSpacingMetres`** decides the cost most of all: half the spacing means four times the pixels.
- **`ResolutionMetres`:** 1.5 pixels if you give none.
- **`Looks`:** 4 by default. More looks give less grain.
- **`MaxDegreeOfParallelism`:** cores for one image; all but one by default.
- **`MaxConcurrentImages`:** 1. Further images wait.
- **`MaxPixels` and `MaxMemoryBytes`:** 110 million pixels and 2 GB for each image. 5 x 5 km at 0.5 m fits.
- **`Speckle = false`** leaves out the grain.

## Time

Measured on 2026-12-22 on a desktop processor (Intel Core i7-12700K, 19 threads, Windows 11), with an artificial town, so without the time to load real data:

| Area | Pixel | Time |
| --- | --- | --- |
| 1 x 1 km | 0.5 m | 1.6 to 1.9 s, after the first image |
| 5 x 5 km | 0.5 m | 38 s, as the first image; up to 0.8 GB of memory |

**On .NET 8 and .NET 10,** measured on 2026-12-25 on the same processor, quiet, commit `6274ed2`, 0.5 m pixels, 19 threads. Each figure is the median of 20 images: four new programs with five images each, after three images to warm up. In brackets the least and the most:

| Area | .NET 8 | .NET 10 | Memory, whole program |
| --- | --- | --- | --- |
| Artificial town, 1 x 1 km | 1.42 s (1.37 to 1.44) | 1.54 s (1.50 to 1.60) | up to 0.6 GB |
| Real place, 1 x 1 km | 1.93 s (1.84 to 2.00) | 1.99 s (1.88 to 2.06) | up to 1.3 GB |
| Real place, 2 x 2 km | 5.52 s (5.35 to 5.58) | 5.71 s (5.51 to 5.91) | up to 2.0 GB |

So .NET 8 was 3 to 8 % faster here; the cause is not known. The images were equal in every value. Power throttling was switched off for the program.

The first request for a real place takes longer, because its data has to be loaded: 23.7 s for the scene of 1 x 1 km on GLO-30 alone, then 2.7 s for the same again. On Windows a program without a window can be about four times slower; see [Slow cores](80-web-backend.md#slow-cores-on-windows).

## Known limits

- **Moving vehicles are missing.** Parked cars are there.
- **Brightness is invented,** chosen to look right. Do not read materials from it.
- **Thin things can be missing.** Posts and masts narrower than half a pixel along the flight path appear or not; a finer pixel helps.
- **The image is made from a straight path** past the area at the aircraft's height. If the radar state has a `Velocity` above 0.1 m/s and the real course differs by more than 5 degrees, the notice `sar.virtual-path` says so.
- **The beam must fall at an angle** between 10 and 85 degrees from the vertical everywhere in the area. Otherwise the request is refused.
- **Steep terrain takes longer** than `Estimate` says before the scene is loaded. `MaxRays` stops an image that gets out of hand.
- **High mountains and anything else more than 500 m above the ground height of the image take longer too:** a ray counts once for each 500 m of height that it is followed through. The usual limit allows for that. `Estimate` does not, so a `MaxRays` of your own can stop such an image halfway.
