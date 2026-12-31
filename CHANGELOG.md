# Changes

classification: [ATTN-PUBLIC]

- **Scope:** What changed from one version to the next?
- **Keywords:** changes, versions, release
- **Status:** current
- **Updated:** 2026-12-31
- **Sources:** the merges into `main`

## 0.3.0 (not released yet)

New: radar images with the help of a graphics card.

**Open fault, do not use the graphics card yet:** in long trials with a real card, one image was wrong without any message, and the card failed twice. In a later trial the card's answer was missing although the driver reported success. The library now notices that and does not use the answer: the processor makes the image. You get a `RayTracerException` instead if you have switched that off, or if your own `ISarImageSink` has already begun. The cause is not known. Without `Sar.Gpu` nothing of this can happen.

### If you use 0.2.0

- **Without a tracer of your own nothing changes:** the pixels of radar images stay as they are.
- **If you give `SarImager` an `IRayTracer` of your own,** two things change:
  - Scenes of moving vehicles no longer go to it. The processor always traces them.
  - If it fails with a `RayTracerException`, the processor now makes the image, with the notice `sar.tracer-fallback`. Before, the image ended with the exception. `SarOptions.FallBackToProcessor = false` brings that back.
- **JSON has one more field:** `Tracer`, in an image and its header. That matters if you check the JSON against a fixed schema.

### New

- `Sar.Gpu`: `VulkanRayTracer` traces the rays of radar images on a graphics card, on Windows and Linux. Without a suitable card, or if it fails, the processor makes the image. Tested on one NVIDIA card on Windows. [How to use it](docs/06-user-guide/70-sar.md#with-a-graphics-card)
- `Sar`: `SarOptions.FallBackToProcessor`, and `Tracer` in `SarImage` and `SarImageHeader`, which names what made the image.
- Demo: `--graphics-card true` makes the radar images with the card, if there is a suitable one.

## 0.2.0 (2026-12-27)

New: moving vehicles in radar images, vehicles that climb with the terrain, and a map reader of the library's own.

### If you use 0.1.0

- **Build your program again.** The constructor of `SarImager` has a new last parameter, which is optional. Your code stays as it is, but a program built against `0.1.0` that makes a `SarImager` does not run with the new files until it is built again. This is the only change to the public interface that breaks anything.
- **Each map extract is prepared once again** at the first use, which takes minutes. The new files take about a quarter of the space. The old ones stay in the cache folder (a folder `map-...` for each extract) and can be deleted.
- **`Mti` gives other numbers for ground vehicles on slopes,** where the terrain comes from a ground model: the speed of a plot changes, and tracks give a climb rate. On a surface model vehicles still count as driving level, with the new notice `mti.climb-unknown`.
- **`Mti` asks for a little more terrain** for ground vehicles, about 15 m on every side of the sector. That matters only if a terrain source of your own covers exactly the sector and refuses more.
- **The pixels of radar images stay as they are** until you give `SarImager` a source of vehicles.
- **JSON has two more fields:** `RoadLeavesTerrain` in the state of a target, and `ExposureSeconds` in an image and its header, null without a source of vehicles. That matters if you check the JSON against a fixed schema.
- **A map extract that is damaged, or uses a part of the format that is not supported,** gives a `DataUnavailableException` that names the reason. Before, it could be another exception. [Which parts](docs/06-user-guide/90-known-limits.md#real-places)
- **OsmSharp and protobuf-net no longer come with `Geo`.** If your own code uses them, refer to them yourself.

### New

- `Sar`: moving ground vehicles in radar images, from the same source as `Mti`: echoes moved and smeared along the flight path, shadows where the vehicles are. Give the source to the constructor of `SarImager` as `targets`. `SarRequest.ExposureSeconds` and `SarOptions.WavelengthMetres` set how long their echoes are collected; the image states the time used in `ExposureSeconds`. [What to expect](docs/06-user-guide/70-sar.md#moving-vehicles)
- `Sar` and `Mti`: ground vehicles climb with the terrain where it comes from a ground model. On a surface model they count as driving level, unless their source gives a climb of its own, with the notices `sar.climb-unknown` and `mti.climb-unknown`.
- `Core`: `GroundMotion` calculates that climb, also for your own code. `TargetState.RoadLeavesTerrain` marks a vehicle on or close to a bridge or in a tunnel; `World` sets it.
- Demo: radar images with the moving vehicles of the simulated world; `--traffic` sets how many there are.

### Changed

- `Geo` reads map extracts with a reader of its own. With OsmSharp and protobuf-net goes the unclear licence of some of OsmSharp's files.

### Corrected

- Guide: the [weather example](docs/06-user-guide/40-weather.md) did not compile in a project on .NET 8 that sets no language version (error CS9202). The library was not affected.

## 0.1.0 (2026-12-26)

First version. There is no earlier one, so this lists what it holds.

- `Core`: positions, scans, scenes, credits, notices and the interfaces between the modules.
- `Geo`: terrain, buildings, bridges, roads, land cover, water and the sea from OpenStreetMap extracts and GeoTIFF or XYZ elevation tiles; estimated ground where only a surface model exists.
- `World`: simulated radar aircraft, air, ground and maritime targets, trees and parked cars.
- `Weather`: rain in spokes and blocks.
- `Mti`: plots and tracks of moving targets.
- `Sar`: radar images with shadows, series that match, PNG output, limits for size and memory.
- `Ppi`: the ground picture of a rotating radar.
- The modules support .NET 8 and .NET 10; the samples need .NET 10. .NET 8 gets no more updates from Microsoft.
- Samples: a command line program for SAR images and a demo in a web browser.
- [User guide](docs/06-user-guide/00-user-guide-index.md) and [known limits](docs/06-user-guide/90-known-limits.md).

Other AI models than the ones that wrote the code have read all modules; the faults they found are fixed or listed as [known limits](docs/06-user-guide/90-known-limits.md).

Do not use the results for navigation, safety or the design of a radar.
