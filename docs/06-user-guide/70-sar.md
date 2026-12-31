# Sar: radar images

classification: [ATTN-PUBLIC]

- **Scope:** How do I make radar images, one or several that match?
- **Keywords:** moving vehicles, exposure, Sar, SAR, SarImager, image, pixel spacing, looks, resolution, shadow, layover, series, PNG, memory, estimate, graphics card, GPU, Vulkan
- **Status:** current
- **Updated:** 2026-12-28
- **Sources:** `src/Xpleria.Xraypro.Sar/SarImager.cs`, `src/Xpleria.Xraypro.Sar/SarImage.cs`, `src/Xpleria.Xraypro.Sar/Output/PngWriter.cs`, `src/Xpleria.Xraypro.Sar/Moving/`, `src/Xpleria.Xraypro.Sar.Gpu/VulkanRayTracer.cs`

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

## Moving vehicles

Give the imager a source of targets, and the vehicles on the move during the exposure are in the image. With the simulated world over a map it is the world itself, so the image and [MTI](50-mti.md) show the same vehicles:

```csharp
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.World;

// "world" is a RadarWorld over a map; "scenes" is the scene source.
var imager = new SarImager(scenes, targets: world);
```

- **The radar needs a speed.** The `PlatformState` must have a `Velocity` of at least 20 m/s over ground, as a state from the world has. Otherwise no moving vehicle is drawn, with a notice.
- **The exposure** is the time over which the echoes are collected. It is calculated from distance, speed and resolution: about 2 s at 10 km, 100 m/s and 0.75 m. `SarRequest.ExposureSeconds` sets it instead; the image and its header state the one used. It is null if the image cannot have moving vehicles.
- **A vehicle that waits** during the whole exposure stands in its true place, like a parked car.

### How they look

A real radar places a moving vehicle wrongly, and so does the library. This looks like an error and is none.

- **The echo is moved along the flight path** if the vehicle drives towards the radar or away from it: against the direction of flight if it moves away, with it if it approaches. At 10 m/s, 10 km away, from a radar at 100 m/s, that is about 1 km. The echo can lie on a roof or a field.
- **The echo is smeared** if the vehicle drives along the flight path: about 40 m at 10 m/s and 2 s. A vehicle that brakes or turns can nearly dissolve.
- **The shadow stays where the vehicle truly is.** It is faint, because each spot is covered only for a part of the exposure: about a quarter darker for a car at 10 m/s. So a road can show a faint trace, and the bright echo lies hundreds of metres away, or outside the image.

With the usual traffic of the simulated world, 0.05 ground vehicles for each square kilometre, a 1 km image rarely has one. `WorldOptions.GroundTargetsPerSquareKilometre` sets the traffic, for images and for MTI.

### Notices

- `sar.moving-not-drawn`: there is a source but the radar has no usable speed, or `ExposureSeconds` is set but there is no source. Without a source and without `ExposureSeconds` there is no notice.
- `sar.exposure-shortened`: an exposure above 32 s is shortened to 32 s for the vehicles, so they are smeared too little.
- `sar.vehicles-left-out` and `sar.shadows-left-out`: more than 1,000 vehicles, more than 50 from outside the loaded area or close to its edge, too little memory, or (for the echo) no data around a vehicle, or a vehicle too fast for this aircraft: its echo would move by more than half its distance. That matters with slow aircraft. If it is too fast for a part of the exposure only, its echo is drawn without that part, so it is too faint, and it counts as well. The notice gives the number. An image in which only the missing part of such an echo would lie may have no notice; that part is not drawn in any image.
- `sar.climb-unknown`: the ground heights come from a surface model, so the echoes of vehicles on slopes are misplaced, see below.
- `sar.outside-vehicles-missing`: the source has no data around the image, took too long, or the area is too large for it. A new attempt may help.

### Limits of moving vehicles

- Ground vehicles only; no ships and no aircraft.
- One exposure around the time of the request for the whole image.
- A moving vehicle has no double reflections.
- A vehicle from outside the loaded area is not hidden by another moving vehicle.
- **Along a road the echo can jump:** at a bend, which in the map is a corner between straight pieces, and on a slope where the climb is no longer known. That is 20 m before and behind a bridge or tunnel, and beside a gap in the terrain; the vehicle then counts as driving level. From a radar 3,000 m up at 100 m/s, the echo of a vehicle at 14 m/s on a slope of 5 percent jumps by about 21 m there.
- A vehicle on a bridge stands on the terrain below it. One that is in a tunnel at any moment of the exposure is not drawn.
- **On slopes the echo is right only on a ground model.** There the library takes the climb of a vehicle from the terrain 15 m ahead of it and 15 m behind it, at most 3 m/s. A surface model has steps at roofs and trees that are steeper than roads, so there every vehicle counts as driving level, unless its source gives a climb of its own: outside the area of your ground model, the echo of the vehicle in the example above is about 21 m from its right place along the flight path. The notice is `sar.climb-unknown`. [MTI](50-mti.md#known-limits) follows the same rule.
- A vehicle that stands much higher than the image and drives at nearly 36 m/s can be missing at the edge of the area that is searched: 100 m of height need about 30 m more. The same holds for one that stands much lower, on the side towards the radar, at any speed.
- With an aircraft hardly faster than 20 m/s, and in very high mountains, a vehicle from outside the loaded area can be missing if its echo reaches only a few metres into the image.
- `Estimate` does not know the vehicles. The first image at a new place also waits some seconds while the source loads the roads.
- With a source of your own: the shadow of a vehicle higher than 10 m that stands just outside the loaded area can be missing, and on a slope a shadow can be slightly too large. A vehicle longer than about 20 m can be missing if only its end reaches into the image.
- In rare cases almost directly below the aircraft, an echo in a slant range image can be too faint, and the notice can count a vehicle that crosses the flight path although nothing is missing.
- An image just below `MaxRays` can be refused because of a vehicle from outside, even if that vehicle would be left out for lack of memory. A higher `MaxRays` helps.

### What moving vehicles cost

- The usual traffic adds nothing measurable to an image.
- **Dense traffic costs more.** Measured on 2026-12-27 at a real place, 1 x 1 km with 0.5 m pixels, on the processor named below, with 8 ground vehicles for each square kilometre, 160 times the usual traffic: about 3.2 s instead of 2.1 s for an exposure of 2 s, and about 6 s for 32 s. The program used up to 2.1 GB of memory.
- **The first image with dense traffic waits for the routes:** about 35 s for an exposure of 2 s, and about 50 s for 32 s. With 32 s the second image was slow too, about 25 s, because the routes did not all fit into their cache. With `WorldOptions.MaxCachedRouteBytes` at 1 GB instead of 128 MB it took 6 s like the others.
- **1,000 vehicles in the image** take about 2.5 times the processor time and make an image of 1.8 s one of 4.0 s.
- **A vehicle from outside the loaded area** that needs a small scene of its own adds about 0.15 s, so the most of 50 about 8 s. Both measured on 2026-12-27 with the same area, pixels and processor.

## With a graphics card

The package `Sar.Gpu` lets a graphics card trace the rays. Add a reference to it and give its tracer to the imager:

```csharp
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Gpu;

// "scenes" is the scene source. Make the tracer once, when the application starts.
var card = new VulkanRayTracer();
Console.WriteLine(card.DeviceName ?? card.UnavailableReason);
var imager = new SarImager(scenes, tracer: card);
```

- **What it needs:** a card with ray tracing and a driver for Vulkan 1.2 with ray queries. Tested on one card only, an NVIDIA RTX 3080 on Windows 11. Cards by AMD and Intel, and Linux with a real card, are not tested.
- **Without a suitable card nothing breaks:** the processor makes the images, and `UnavailableReason` says why.
- **Keep one tracer** for the whole application, also for several imagers, and dispose it after the last image. Disposing waits until the images that are still being made no longer need the card.
- **Every answer of the card is checked for completeness.** If hits are missing or left over from an earlier batch, they do not reach the image, and the card counts as failed. The check does not notice a wrong value, a single ray that the card left out, or a gap in the middle of the rays on their way to the card.
- **If the card fails or has no room,** or if a ray for it is invalid through a mistake in the library, the processor makes the image from the start, with the notice `sar.tracer-fallback`. An image that goes to an `ISarImageSink` of your own can change only before `BeginAsync`; after that it ends with a `RayTracerException`. `SarOptions.FallBackToProcessor = false` always gives the exception instead.
- **After a failure** the next image tries the card again, as soon as nothing runs on the old one any more. The tracer gives up after two losses without a finished image between them, or when the card has twice in all given no answer or an incomplete one. A new tracer starts afresh. On a very overloaded machine such an image can take longer than the 10 s that the tracer gives the card to answer, because the system starts threads late. You can cancel it at any time.
- **`SarImage.Tracer`** and `SarImageHeader.Tracer` say what made an image: `vulkan/1` or `processor/1`.
- **`VulkanRayTracerOptions.MaxCardMemoryBytes`** limits the memory of the card for all images together. By default it is 80 % of what the driver says the application can use, or half of the card's memory if the driver does not say. An image waits up to 10 s for room, then the processor makes it.
- **`SarOptions.MaxMemoryBytes` does not contain** what the tracer keeps in the computer's memory for the traffic to the card: about 46 MB on a processor with 20 threads, however many images are made.
- **Moving vehicles** are always traced by the processor; the ground and the buildings around them by the card.

**Neighbouring images of a series** are equal where they overlap if the processor made both. An image from the graphics card can differ slightly from its neighbour: hardly visible, but not equal in every pixel. If you compare pixels or join images exactly, make the whole series with a `SarImager` that was created without a graphics-card tracer. `SarImage.Tracer` says which one made an image.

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

- **Brightness is invented,** chosen to look right. Do not read materials from it.
- **Thin things can be missing.** Posts and masts narrower than half a pixel along the flight path appear or not; a finer pixel helps.
- **The image is made from a straight path** past the area at the aircraft's height. If the radar state has a `Velocity` above 0.1 m/s and the real course differs by more than 5 degrees, the notice `sar.virtual-path` says so.
- **The beam must fall at an angle** between 10 and 85 degrees from the vertical everywhere in the area. Otherwise the request is refused.
- **Steep terrain takes longer** than `Estimate` says before the scene is loaded. `MaxRays` stops an image that gets out of hand.
- **High mountains and anything else more than 500 m above the ground height of the image take longer too:** a ray counts once for each 500 m of height that it is followed through. The usual limit allows for that. `Estimate` does not, so a `MaxRays` of your own can stop such an image halfway.
