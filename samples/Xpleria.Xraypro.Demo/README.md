# Demo in a web browser

classification: [ATTN-PUBLIC]

- **Scope:** How do I see the library's products in a web page?
- **Keywords:** sample, demo, web, MTI, weather, radar aircraft, graphics card
- **Status:** active
- **Updated:** 2026-12-28
- **Sources:** [DemoApp.cs](DemoApp.cs), [page.html](page.html)

## Run

With the .NET SDK named in `global.json`, from the root of the repository, on Windows or Linux:

```text
dotnet run -c Release --project samples/Xpleria.Xraypro.Demo
```

Then open <http://127.0.0.1:5080>. The program listens on this machine only; `--urls <address>` changes that.

## With map data

Radar images, ground targets and ships need a map and terrain. Put these files into one folder:

- **Map:** exactly one OpenStreetMap extract, `*.osm.pbf`, for example from [Geofabrik](https://download.geofabrik.de/). Licence: [ODbL 1.0](https://opendatacommons.org/licenses/odbl/1-0/).
- **Terrain:** `Copernicus_DSM_*.tif` tiles of [Copernicus GLO-30](https://dataspace.copernicus.eu/explore-data/data-collections/copernicus-contributing-missions/collections-description/COP-DEM) ([licence](https://documentation.dataspace.copernicus.eu/APIs/SentinelHub/Data/DEM/resources/license/License-COPDEM-30.pdf)). For parts of Baden-Württemberg, `dgm1_*.zip` tiles of bare ground from [Open GeoData](https://opengeodata.lgl-bw.de/) ([dl-de/by-2-0](https://www.govdata.de/dl-de/by-2-0)) are more exact.

The map and the terrain must cover 25 km around the example place, 47.65° N 9.48° E, and the aircraft's path there. For data of another region, give a place inside it:

```text
dotnet run -c Release --project samples/Xpleria.Xraypro.Demo -- --data <folder> --place 47.65,9.48
```

The first start sorts the map, which takes several minutes; the page works meanwhile. The sorted files are kept in the user's local application data, or in the folder given with `--cache <folder>`.

### More traffic, to see moving vehicles

The simulated world has 0.05 ground vehicles for each square kilometre, so a radar image of 1 km rarely shows a moving one. `--traffic <number>` sets it, from 0 to 5, for the radar images and the ground targets alike:

```text
dotnet run -c Release --project samples/Xpleria.Xraypro.Demo -- --data <folder> --traffic 0.5
```

0.5 is ten times the normal traffic. The first ground targets then take longer, about 40 seconds. If they are not ready, ask again: the work goes on where it stopped.

In a town the echo of a vehicle is hard to find between the walls. It shows best where it lands on open ground or water, for example near the shore of a lake.

### With a graphics card

`--graphics-card true` lets a [suitable card](../../docs/06-user-guide/70-sar.md#with-a-graphics-card) trace the rays of the radar images. The console names the card, or the reason why there is none; then the processor makes the images as usual.

```text
dotnet run -c Release --project samples/Xpleria.Xraypro.Demo -- --data <folder> --graphics-card true
```

## What it shows so far

A radar aircraft on its track, air targets as plots and tracks, and weather, with the credits and notices of each; these need no data. With data also ground targets, ships, the outlines of water areas, radar images (SAR) of a chosen place, with its moving ground vehicles as a real radar shows them, and a map of the same area, and the round radar picture (PPI) of the ground within 10 km of the point below the aircraft, drawn as flat at the terrain height there.

## Known limits

- **The sea has no outline:** only water areas of the map are drawn, not coastlines.
- **A radar image is made one at a time;** finished ones are kept for 15 minutes at most, five at most.
