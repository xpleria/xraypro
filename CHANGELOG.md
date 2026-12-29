# Changes

classification: [ATTN-PUBLIC]

- **Scope:** What changed from one version to the next?
- **Keywords:** changes, versions, release
- **Status:** current
- **Updated:** 2026-12-29
- **Sources:** the merges into `main`

## 0.3.0 (not released yet)

- `Sar.Gpu`, a package that traces the rays of radar images on a graphics card, is being built. Its first part is in the source code on `main`, without a NuGet package. Do not use it yet: a card that fails or has too little memory still ends the image with an exception. In long trials of the next part, which is not on `main`, one image from a real card was wrong without any message, and the card failed twice. The cause is not known, nor whether the first part has the same fault.

## 0.2.1 (2026-12-29)

The modules are packages on NuGet now, one for each. The code is that of `0.2.0`, so the calculations stay the same; products and PNG files name `0.2.1` as their version.

- **If you referred to the projects in a clone,** you can take the packages instead, for example with `dotnet add package Xpleria.Xraypro.Sar`. Every module except `Core` itself brings `Core` along.
- Every package has a readme, and those of `Geo` and `Sar` also carry the licence of the package they use.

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
