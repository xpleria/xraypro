# Modules and packages

classification: [ATTN-PUBLIC]

- **Scope:** Which modules exist, what may each depend on, and how are they packaged?
- **Keywords:** modules, dependencies, Core, Geo, World, Weather, Mti, Ppi, Sar, .NET 10, packages, licences, repository layout
- **Status:** forge: active
- **Updated:** 2026-12-23
- **Sources:** [requirements, "Constraints"](../../../../docs/02-requirements.md); .NET release list and NuGet package metadata, linked in place, read 2026-12-22

Approved on 2026-12-22. `net10.0` as the only target is **provisional** until the first user's .NET version is known.

## Module map

Every module depends on `Core` and on no other module. The one exception comes after `0.1.0`: a graphics-card package that extends `Sar`.

```text
 data and world                 products
 Geo ----+                +---- Weather
         +----> Core <----+---- Mti
 World --+                +---- Ppi
                          +---- Sar <---- Sar.Gpu (later)

 Demo ----> all of them
```

| Module | Job | Implements (from Core) | Needs (from Core) |
| --- | --- | --- | --- |
| `Core` | Shared types, frames, request conventions, interfaces, random numbers, credits | - | - |
| `Geo` | OSM and elevation readers, cache, ground estimate, building heights, scene assembly | `IMapSource`, `IElevationSource`, `ISceneSource` | `IPropSource` (optional) |
| `World` | Radar aircraft and their regions, air, ground and maritime targets, props | `IPlatformSource`, `ITargetSource`, `IPropSource` | `IMapSource` for roads, water and props |
| `Weather` | Volumetric weather and its spokes | - | `IPlatformSource` (optional) |
| `Mti` | Plots and tracks for one data type in a sector | - | `ITargetSource`; `ISceneSource` (optional, for masking: it gives terrain already in a local frame); `IPlatformSource` (optional) |
| `Ppi` | PPI spokes from terrain, map and props | - | `ISceneSource`; `IPlatformSource` (optional) |
| `Sar` | SAR images, ray tracer, image writers | - | `ISceneSource`; `ITargetSource` (optional, for moving vehicles); `IPlatformSource` (optional) |

The build itself checks this: any other reference between modules is error `XRP0001`. A test builds small projects with forbidden references and expects that error.

### Using one module on its own

| Module | Smallest useful setup |
| --- | --- |
| `Geo` | A map file and an elevation file; returns typed features and heights with credits |
| `World` | A seed and one aircraft; air targets need no data. Ground and maritime targets need a map source |
| `Weather` | A seed; the radar position comes with the request |
| `Mti` | Any `ITargetSource`, for example the application's own list of targets |
| `Ppi`, `Sar` | A `Scene` built by hand, for example one box on flat ground, wrapped in `FixedSceneSource` (in `Core`) |

The hand-built scene is also what the reference tests use, so standalone use is exercised by every test run.

## Interfaces in Core, implementations outside

`Core` contains the interfaces between modules, so it must stay small and stable. A type enters `Core` only if two modules exchange it. Internal helpers that two modules happen to need are not a reason.

## Target framework

`net10.0` only (provisional: if the first user's backend runs on an older version, this is decided again, at the latest before `0.1.0` is tagged). To keep such a change cheap, `Core` takes the older way where something exists only in .NET 10 and an equally good older way exists. It gets no second target and no extra work beyond that. .NET 10 is the long-term support release, supported until 14 November 2028. .NET 11 is a standard-term release with the same end date, and .NET 8 and 9 ended on 10 November 2026 ([.NET releases](https://github.com/dotnet/core/blob/main/releases.md)). A `net10.0` library also runs in a .NET 11 application. Older targets would cost the hardware vector types that the ray tracer relies on and serve nobody known.

Plain managed code, `AnyCPU`. Windows and Linux on x64 are built and tested on every push. Arm64 should work but is not claimed until tested.

## Repository layout

```text
Xpleria.Xraypro.slnx
Directory.Build.props        net10.0, nullable, warnings as errors, one version for all
Directory.Packages.props     every package version in one place
src/Xpleria.Xraypro.Core/    ... .Geo, .World, .Weather, .Mti, .Ppi, .Sar
samples/Xpleria.Xraypro.Demo/
tests/Xpleria.Xraypro.<Module>.Tests/
benchmarks/Xpleria.Xraypro.Benchmarks/
data/                        ignored by Git; local extracts and cache
```

Assembly, root namespace and package share one name. All packages share one version, because they exchange `Core` types; mixed versions are not supported. The projects are set up so that they can be packed, but publishing a package needs a separate owner decision.

## Third-party packages

The rule: permissive licence, commercial use free of charge, managed code where possible. `Core`, `World`, `Weather`, `Mti` and `Ppi` use the .NET base library only.

| Need | Proposed | Licence | Linux | Notes |
| --- | --- | --- | --- | --- |
| Triangulate building footprints with holes (`Sar`) | [LibTessDotNet](https://www.nuget.org/packages/LibTessDotNet) 1.1.15 | package MIT; tessellator code under [SGI Free Software License B 2.0](https://github.com/speps/LibTessDotNet/blob/master/LICENSE.txt) | managed | Accepts self-touching outlines, which real map data contains. Kept behind one internal class |
| Read OSM extracts, PBF format (`Geo`) | [OsmSharp](https://www.nuget.org/packages/OsmSharp) 6.2.0 | [MIT](https://github.com/OsmSharp/core/blob/develop/LICENSE.md); depends on protobuf-net (Apache-2.0) | managed | [note 41](../41-radar-products-data-sources.md) recommends regional PBF extracts |
| Read GeoTIFF elevation (`Geo`) | [BitMiracle.LibTiff.NET](https://www.nuget.org/packages/BitMiracle.LibTiff.NET) 2.4.660 | [BSD 3-clause style](https://github.com/BitMiracle/libtiff.net/blob/master/license.txt) | managed | GLO-30 comes as GeoTIFF. DGM1 of the test place comes as XYZ text ([note 45](../45-radar-products-test-references.md)), which the library reads itself without a package. A real GLO-30 tile was read on 2026-12-23: 3,600 x 3,600 cells, at the expected place |
| Tests | [xunit.v3](https://www.nuget.org/packages/xunit.v3) 4.0.4, [CsCheck](https://www.nuget.org/packages/CsCheck) 5.0.2 | Apache-2.0 | managed | Not shipped |
| Public API file (all modules) | [Microsoft.CodeAnalysis.PublicApiAnalyzers](https://www.nuget.org/packages/Microsoft.CodeAnalysis.PublicApiAnalyzers) 5.6.0 | MIT | yes | Build only, not shipped. Added in slice S1: a public type missing from `PublicAPI.Unshipped.txt` breaks the build |
| Benchmarks | [BenchmarkDotNet](https://www.nuget.org/packages/BenchmarkDotNet) 0.15.8 | MIT | yes | Not shipped |

Written in the library instead of taken from a package:

- **PNG writer:** 8 and 16-bit grey with embedded credits, on the base library's `ZLibStream`. Small, and avoids a graphics package for one format.
- **Geodesy:** WGS84 to Earth-centred to local frames, from published formulas. DGM1 comes on a UTM grid (EPSG:25832), so a transverse Mercator projection is needed; the series of [Karney 2011](https://doi.org/10.1007/s00190-011-0445-3) is the reference.
- **Random numbers:** Philox 4x32-10, checked against its published test vectors (see [40-simulation.md](40-simulation.md)).

### Packages rejected

| Package | Reason |
| --- | --- |
| SixLabors.ImageSharp 4 | [Split licence](https://sixlabors.com/pricing/): closed-source, for-profit users above 1 million USD yearly revenue need a paid licence when they reference it directly, and builds need a licence key. Not a burden to place on users of an MIT library |
| ProjNET 2.1 | LGPL-2.1-or-later ([package metadata](https://www.nuget.org/packages/ProjNET)). Usable, but adds copyleft duties for one projection |
| FluentAssertions 8 | [Free for non-commercial use only](https://github.com/fluentassertions/fluentassertions/blob/main/LICENSE) |
| MaxRev.Gdal.Core | MIT wrapper, but brings the large native GDAL library per platform. Reconsider only if many raster formats are needed |
| Embree bindings | Apache-2.0 and fast, but native. The requirement is rendering directly in C#. It can still be added by anyone behind the ray-tracing interface |
| ComputeSharp | MIT, but builds on DirectX 12, so Windows only. For the later graphics-card version, [note 44](../44-radar-products-graphics-card.md) compares it with others |

## Format writers

The first version contains the PNG writer and no radar exchange format. ASTERIX, STANAG 4607 or GeoTIFF writers would each be an optional package of its own that depends on `Core` and the product module it writes. Before an ASTERIX writer is built, the terms of the CAT048 and CAT062 documents must be settled: they exclude commercial purposes ([note 43](../43-radar-products-radar-formats.md)).

Both reader packages are tried on real files in slices S6 and S7 of [85-build-order.md](85-build-order.md). If one fails, it can be replaced behind `IMapSource` or `IElevationSource`.
