# Changes

classification: [ATTN-PUBLIC]

- **Scope:** What changed from one version to the next?
- **Keywords:** changes, versions, release
- **Status:** current
- **Updated:** 2026-12-27
- **Sources:** the merges into `main`

## 0.2.0 (not released yet)

- `Sar`: moving ground vehicles in radar images, from the same source as `Mti`: echoes moved and smeared along the flight path, shadows where the vehicles are. `SarRequest.ExposureSeconds` is new, and `SarImager` takes a source of targets as its last, optional parameter: code stays as it is, but a program built against `0.1.0` must be built again.
- `Mti` and `Sar`: **ground vehicles climb with the terrain** where it comes from a ground model. That changes the speed of MTI plots on slopes, and tracks give a climb rate. On a surface model vehicles count as driving level, unless their source gives a climb of its own, with the notices `mti.climb-unknown` and `sar.climb-unknown`.
- `Core`: `GroundMotion` calculates that climb, also for your own code. `TargetState.RoadLeavesTerrain` marks a vehicle on or close to a bridge or in a tunnel; `World` sets it.
- Demo: radar images with the moving vehicles of the simulated world; `--traffic` sets how many there are.
- **`Geo` reads map extracts with a reader of its own.** The packages OsmSharp and protobuf-net are gone, and with them the unclear licence of some of OsmSharp's files.
- **Each map extract is prepared once again** at the first use after the update, which takes minutes. The new files take about a quarter of the space. The old ones stay in the cache folder (a folder `map-...` for each extract) and can be deleted.
- A damaged extract, and one that uses a part of the format that is not supported, gives a `DataUnavailableException` that names the reason.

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
