# Modules and packages

classification: [ATTN-PUBLIC]

- **Scope:** Which modules exist, what may each depend on, and how are they packaged?
- **Keywords:** modules, dependencies, Core, Geo, World, Weather, Mti, Ppi, Sar, .NET 8, .NET 10, packages, licences, repository layout
- **Status:** forge: active
- **Updated:** 2026-12-28
- **Sources:** [requirements, "Constraints"](../../../../docs/02-requirements.md); .NET release list and NuGet package metadata, linked in place, read 2026-12-22

Approved on 2026-12-22. The modules support .NET 8 and .NET 10 since 2026-12-25.

## Module map

Every module depends on `Core` and on no other module. The one exception is `Sar.Gpu`, a graphics-card package that extends `Sar` and may refer to it. It was decided on 2026-12-28 and is not built yet.

```text
 data and world                 products
 Geo ----+                +---- Weather
         +----> Core <----+---- Mti
 World --+                +---- Ppi
                          +---- Sar <---- Sar.Gpu (being built)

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
| `Sar.Gpu` | Ray tracer on a graphics card, `IRayTracer` from `Sar` | - | - |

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

**The modules support .NET 8 and .NET 10** (`net8.0` and `net10.0`; decided on 2026-12-25, because the first user's backend runs on .NET 8 and may be upgraded later). The demos and the benchmarks need .NET 10. Building anything needs the .NET 10 SDK.

- **.NET 8 gets no more updates from Microsoft** since 10 November 2026, security fixes included. .NET 10 is the long-term support release, supported until 14 November 2028 ([.NET releases](https://github.com/dotnet/core/blob/main/releases.md)). An application on .NET 9 gets the `net8.0` build, one on .NET 11 the `net10.0` build; neither is tested.
- **One public API.** Every module has one list of public types for both targets, and the build fails if a target differs from it.
- **All module tests run on both versions,** on Windows and Linux. One exception: the tests of the build rules start builds of both targets themselves, so they run once, on .NET 10.
- **What .NET 8 lacks or does differently has one definition each:** the lock type (`Directory.Build.props`), three vector operations (`NativeVectors`), sine and cosine together (`Trigonometry`) and the reflected direction (`Reflection`). The last two exist in .NET 8 but round differently there. A test refuses direct calls of them in a module.
- **Same results.** On 2026-12-25 nine SAR images (five of an invented town, four with real data), each with and without speckle, and the scene, targets, weather and ground picture were made on both versions on one Windows PC: every value was equal, bit for bit. So were four images with moving vehicles and real data. PNG files differ in size, because .NET 8 packs them in another way; the pixels are equal.
- **Times:** on 2026-12-25 SAR images took 3 to 8 % less time on .NET 8 than on .NET 10 ([figures](../../../../docs/06-user-guide/70-sar.md#time)); the cause was not looked for. The other products were not timed on .NET 8.

Rejected: `net8.0` alone, which also runs on .NET 10 but would be built without what is new there; `netstandard2.0`, which has no hardware vector types.

Plain managed code, `AnyCPU`. Windows and Linux on x64 are built and tested on every push. Arm64 should work but is not claimed until tested.

## Repository layout

```text
Xpleria.Xraypro.slnx
Directory.Build.props        target frameworks, nullable, warnings as errors, one version for all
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
| Read GeoTIFF elevation (`Geo`) | [BitMiracle.LibTiff.NET](https://www.nuget.org/packages/BitMiracle.LibTiff.NET) 2.4.660 | [BSD 3-clause style](https://github.com/BitMiracle/libtiff.net/blob/master/license.txt) | managed | GLO-30 comes as GeoTIFF. DGM1 of the test place comes as XYZ text ([note 45](../45-radar-products-test-references.md)), which the library reads itself without a package. A real GLO-30 tile was read on 2026-12-23: 3,600 x 3,600 cells, at the expected place |
| Tests | [xunit.v3](https://www.nuget.org/packages/xunit.v3) 4.0.4, [CsCheck](https://www.nuget.org/packages/CsCheck) 5.0.2 | Apache-2.0 | managed | Not shipped |
| Public API file (all modules) | [Microsoft.CodeAnalysis.PublicApiAnalyzers](https://www.nuget.org/packages/Microsoft.CodeAnalysis.PublicApiAnalyzers) 5.6.0 | MIT | yes | Build only, not shipped. Added in slice S1: a public type missing from `PublicAPI.Unshipped.txt` breaks the build |
| Vulkan from C# (`Sar.Gpu` only, from slice C1) | [Silk.NET.Vulkan](https://www.nuget.org/packages/Silk.NET.Vulkan/2.23.0) and [Silk.NET.Vulkan.Extensions.KHR](https://www.nuget.org/packages/Silk.NET.Vulkan.Extensions.KHR/2.23.0) 2.23.0 | MIT | yes | Decided on 2026-12-28 (P-41). They bring `Silk.NET.Core` and some small Microsoft packages; C1 lists all of them with their licences in the third-party notices. The Vulkan loader itself comes with the card's driver or the system and is not shipped |
| Benchmarks | [BenchmarkDotNet](https://www.nuget.org/packages/BenchmarkDotNet) 0.15.8 | MIT | yes | Not shipped |

Written in the library instead of taken from a package:

- **PNG writer:** 8 and 16-bit grey with embedded credits, on the base library's `ZLibStream`. Small, and avoids a graphics package for one format.
- **Map extracts in PBF format, reader and writer** (since 2026-12-26). Written from the public description only: the OpenStreetMap wiki page [PBF Format](https://wiki.openstreetmap.org/wiki/PBF_Format), [`fileformat.proto`](https://github.com/openstreetmap/OSM-binary/blob/master/osmpbf/fileformat.proto) and [`osmformat.proto`](https://github.com/openstreetmap/OSM-binary/blob/master/osmpbf/osmformat.proto), the [encoding of protocol buffers](https://protobuf.dev/programming-guides/encoding/), and RFC 1950 and 1951 for zlib. Unpacking is the base library's `ZLibStream`. What it reads and refuses is in [the architecture](../../../../docs/03-architecture.md#pbf-source-and-selection).
- **Geodesy:** WGS84 to Earth-centred to local frames, from published formulas. DGM1 comes on a UTM grid (EPSG:25832), so a transverse Mercator projection is needed; the series of [Karney 2011](https://doi.org/10.1007/s00190-011-0445-3) is the reference.
- **Random numbers:** Philox 4x32-10, checked against its published test vectors (see [40-simulation.md](40-simulation.md)).

### Packages rejected

| Package | Reason |
| --- | --- |
| SixLabors.ImageSharp 4 | [Split licence](https://sixlabors.com/pricing/): closed-source, for-profit users above 1 million USD yearly revenue need a paid licence when they reference it directly, and builds need a licence key. Not a burden to place on users of an MIT library |
| OsmSharp 6.2.0 | Used until 2026-12-26. The package is under MIT, but some of its source files name the GPL; it also brings protobuf-net 2.3.7 |
| ProjNET 2.1 | LGPL-2.1-or-later ([package metadata](https://www.nuget.org/packages/ProjNET)). Usable, but adds copyleft duties for one projection |
| FluentAssertions 8 | [Free for non-commercial use only](https://github.com/fluentassertions/fluentassertions/blob/main/LICENSE) |
| MaxRev.Gdal.Core | MIT wrapper, but brings the large native GDAL library per platform. Reconsider only if many raster formats are needed |
| Embree bindings | Apache-2.0 and fast, but native. The requirement is rendering directly in C#. It can still be added by anyone behind the ray-tracing interface |
| ComputeSharp | MIT, but builds on DirectX 12, so Windows only. [Note 44](../44-radar-products-graphics-card.md) compares it with others |

## Format writers

The first version contains the PNG writer and no radar exchange format. ASTERIX, STANAG 4607 or GeoTIFF writers would each be an optional package of its own that depends on `Core` and the product module it writes. Before an ASTERIX writer is built, the terms of the CAT048 and CAT062 documents must be settled: they exclude commercial purposes ([note 43](../43-radar-products-radar-formats.md)).

Both reader packages are tried on real files in slices S6 and S7 of [85-build-order.md](85-build-order.md). If one fails, it can be replaced behind `IMapSource` or `IElevationSource`.
