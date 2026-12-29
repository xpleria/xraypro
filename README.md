# Xraypro

<!--
classification: [ATTN-PUBLIC]
-->

Xraypro is a C# library that makes the pictures and reports of an airborne radar: SAR (synthetic aperture radar) images, moving targets, weather and ground pictures. Weather and ground pictures come as spokes, one for each direction of the beam; moving targets come as plots (single measurements) and tracks (targets followed over time). The [user guide](docs/06-user-guide/00-user-guide-index.md#words) explains the words. It takes real places from OpenStreetMap and free elevation data, and simulates the aircraft, vehicles, vessels and rain around them.

It is meant for programs that need believable radar products without a radar, such as simulations and demonstrations. The geometry is calculated; how bright things look is simplified.

## State

**The current version is `0.2.1`** ([what is new](CHANGELOG.md)). Each module is a package on NuGet, except `Sar.Gpu`; the source code has the tag `v0.2.1` on GitHub. `main` can be ahead of the tag, so read the [guide at the tag](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/00-user-guide-index.md) when you use the packages, and the public interface can still change in later versions.

Other AI models than the ones that wrote the code have read all modules; the faults they found are fixed or listed as [known limits](docs/06-user-guide/90-known-limits.md). The build and the tests run on Windows and Linux for every change.

## Modules

Install the modules you want, for example `dotnet add package Xpleria.Xraypro.Sar`. Every module except `Core` itself brings `Core` along, and none depends on any other. The one exception is `Sar.Gpu`, which adds to `Sar`; it is only in the source code on `main` and has no package yet.

| Module | What it does | State |
| --- | --- | --- |
| `Xpleria.Xraypro.Core` | Positions, scans, scenes, credits and the interfaces between the modules | works |
| `Xpleria.Xraypro.Geo` | Reads OpenStreetMap extracts and elevation files and builds the scene: terrain, buildings, bridges, roads, water | works |
| `Xpleria.Xraypro.World` | Simulates radar aircraft, air, ground and maritime targets, trees and parked cars | works |
| `Xpleria.Xraypro.Weather` | Rain as the radar sees it, in spokes and blocks | works |
| `Xpleria.Xraypro.Mti` | Plots and tracks of moving targets: air, ground or maritime | works |
| `Xpleria.Xraypro.Sar` | Synthetic aperture radar images with shadows and moving vehicles, and a PNG writer | works |
| `Xpleria.Xraypro.Ppi` | Ground picture of a rotating radar, in spokes and blocks | works |
| `Xpleria.Xraypro.Sar.Gpu` | Traces the rays of radar images on a graphics card | being built, do not use it yet |

## What it does not do

- **It is not a measuring instrument.** Echo strengths come from simple invented tables, not from measured materials. Do not use the results for navigation, safety or the design of a radar.
- **No graphics card yet.** The packages run on the processor only. `Sar.Gpu` on `main` is not ready: [do not use it yet](CHANGELOG.md).
- **No downloads.** You bring the map and elevation files.
- **No exchange formats and no GeoTIFF.** Results are C# objects; SAR images can also be written as PNG.

## Build it

To use the packages you don't need this section. To build the source code, the demos and the tests, you need Git and the .NET 10 SDK, version 10.0.400 or a later 10.0 version. The tests also need the .NET 8 runtime.

**The modules run in applications on .NET 8 and .NET 10;** the demos need .NET 10. .NET 8 gets no more updates from Microsoft since 10 November 2026, security fixes included, so prefer .NET 10 where you can. SAR images take [about as long on both](docs/06-user-guide/70-sar.md#time); all other published times are from .NET 10.

```text
git clone https://github.com/xpleria/xraypro.git
cd xraypro
dotnet build Xpleria.Xraypro.slnx -c Release
dotnet test --solution Xpleria.Xraypro.slnx -c Release --no-build
```

The modules and their tests are built for two .NET versions, so a full build or test run can need more than 4 GB of memory. With less to spare, let fewer programs run at once: add `-m:3` to the build and `--max-parallel-test-modules 4` to the test run.

## A first image

This needs no data files and no clone: one building on level ground, seen by a radar 10 km to the west. If you have a clone, make the program outside it; inside, the build settings of Xraypro would apply to it.

```text
dotnet new console -o FirstImage
dotnet add FirstImage/FirstImage.csproj package Xpleria.Xraypro.Sar
```

Put this into `FirstImage/Program.cs`:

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

Then run it:

```text
dotnet run -c Release --project FirstImage
```

`first-image.png` is written to the folder that you run the command in, and has 400 x 400 pixels. The radar looks from left to right. The bright line is the wall that faces the radar; the grain is normal for radar pictures. To the right of the building is a dark strip, about 54.5 m long. 50 m of it is the shadow on the ground: 15 m of height, and the beam falls 3 m on every 10 m. The other 4.5 m come from the roof, which a radar shows nearer to itself than the foot of the building.

**The code above is compiled and run by the tests,** so it fits the version you see here.

## Demo in a browser

![The demo page: aircraft, targets, weather and the ground picture on real data](docs/images/demo.png)

Left, the wide view: about 100 km around the radar aircraft (the star), with targets (triangles; yellow squares are single radar measurements) and rain (blue). Right, the ground picture: 10 km around the same aircraft, brighter where the echo is stronger.

Map data © OpenStreetMap contributors, [ODbL 1.0](https://opendatacommons.org/licenses/odbl/1-0/). Terrain: produced using Copernicus WorldDEM-30 © DLR e.V. 2010-2014 and © Airbus Defence and Space GmbH 2014-2018 provided under COPERNICUS by the European Union and ESA; all rights reserved ([licence](https://documentation.dataspace.copernicus.eu/APIs/SentinelHub/Data/DEM/resources/license/License-COPDEM-30.pdf)). The aircraft, targets and weather are simulated.

In a [clone of the repository](#build-it):

```text
dotnet run -c Release --project samples/Xpleria.Xraypro.Demo
```

Then open <http://127.0.0.1:5080>. The [demo's page](samples/Xpleria.Xraypro.Demo/README.md) says which data files it takes.

## An image of a real place

The [command line sample](samples/Xpleria.Xraypro.Sar.Demo/README.md) makes one from an OpenStreetMap extract and elevation files. Its page says which files you need, where they come from and how long the first run takes.

## Documentation

- [docs/README.md](docs/README.md): map of the documentation
- [Requirements](docs/02-requirements.md): what the library must do
- [Map data](docs/03-architecture.md): how map files are read
- [User guide](docs/06-user-guide/00-user-guide-index.md): a page for each module, one for web backends, and the [known limits](docs/06-user-guide/90-known-limits.md)
- [Changes](CHANGELOG.md)

## Licence

The code is under the [MIT licence](LICENSE). `Geo` uses the package BitMiracle.LibTiff.NET, `Sar` uses LibTessDotNet, and `Sar.Gpu` uses Silk.NET with a few packages from Microsoft; their licences are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

**Map and elevation data have licences too, and those reach the results.** Every product carries the credits of the data it was made from, in `Info.Credits`. Whoever shows a product shows its credits with it; `ToDisplayText()` gives the line. OpenStreetMap data is under the ODbL, which can also bind data you derive from it and pass on.
