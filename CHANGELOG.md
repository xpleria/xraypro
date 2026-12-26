# Changes

classification: [ATTN-PUBLIC]

- **Scope:** What changed from one version to the next?
- **Keywords:** changes, versions, release
- **Status:** current
- **Updated:** 2026-12-26
- **Sources:** the merges into `main`

## 0.1.0 (not released yet)

First version. There is no earlier one, so this lists what it holds.

- `Core`: positions, scans, scenes, credits, notices and the interfaces between the modules.
- `Geo`: terrain, buildings, bridges, roads, land cover, water and the sea from OpenStreetMap extracts and GeoTIFF or XYZ elevation tiles; estimated ground where only a surface model exists.
- `World`: simulated radar aircraft, air, ground and maritime targets, trees and parked cars.
- `Weather`: rain in spokes and blocks. Since the review a scan that is cut at the region's edge can have more blocks at the far end; the others keep their values.
- `Mti`: plots and tracks of moving targets.
- `Sar`: radar images with shadows, series that match, PNG output, limits for size and memory.
- `Ppi`: the ground picture of a rotating radar.
- The modules support .NET 8 and .NET 10; the samples need .NET 10. .NET 8 gets no more updates from Microsoft.
- Samples: a command line program for SAR images and a demo in a web browser.
- [User guide](docs/06-user-guide/00-user-guide-index.md) and [known limits](docs/06-user-guide/90-known-limits.md).

The independent review of the code is not finished. Do not use the results for navigation, safety or the design of a radar.
