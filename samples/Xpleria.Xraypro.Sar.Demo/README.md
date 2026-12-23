# Radar image from the command line

classification: [ATTN-PUBLIC]

- **Scope:** How do I make a radar image of a real place with this sample, and what does it write?
- **Keywords:** sample, command line, SAR, OpenStreetMap, DGM1, GLO-30, PNG, credits, series
- **Status:** active
- **Updated:** 2026-12-23
- **Sources:** [Program.cs](Program.cs), [MarksSink.cs](MarksSink.cs), [LGL Open GeoData](https://www.lgl-bw.de/Produkte/Open-Data/index.html)

## Data

Put these files into one folder. The sample downloads nothing.

- **Map:** exactly one OpenStreetMap extract, `*.osm.pbf`, for example from [Geofabrik](https://download.geofabrik.de/).
- **Bare ground:** `dgm1_*.zip` tiles in UTM zone 32, as the survey office of Baden-Württemberg offers them ([Open GeoData](https://opengeodata.lgl-bw.de/)).
- **Rest of the world:** `Copernicus_DSM_*.tif` tiles of Copernicus GLO-30. They are used where no bare ground covers the area, and are less exact there.

## Run

```text
dotnet run -c Release --project samples/Xpleria.Xraypro.Sar.Demo -- --data <folder> --place 47.651,9.481 --out image.png --map map.svg
```

- **The first run with a map file sorts it once.** For an extract of 130 MB this took 429 s. The result is kept in the cache folder; moving or replacing the map file means sorting again.
- **Keep the data and cache folders on a fast disk.** The map file is read three times, and thousands of small files are written.
- Without arguments the program lists all options.

## What it writes

- **`image.png`:** the image, with the credits in its text fields. The box in its lower left corner shows north, the direction in which the radar looks (`RADAR`) and a scale. It covers the image there; `--marks off` leaves it out, for example to measure in the image or to lay it over the map.
- **`image.info.json`:** time, seeds, credits, notices, and where the building heights come from.
- **`image.placement.json`:** the corners, the size and the series. Pass it with `--series` to make an adjoining image that matches.
- **`map.svg`, if asked for:** the map of the same area in the same pixels. Higher ground and everything that stands on the ground appear nearer to the radar in the image than on the map.

## In a program that stays running

The first request after a start is much slower than the later ones. With the data of the test place, 19 DGM1 files, it took 6.7 s with a filled cache folder and 12.1 s without one; later requests took 1 to 2 s. These are the times to place an area (`ResolveAsync`), without the image.

- **Create the sources once and keep them.** A new source object starts from the beginning.
- **Give both sources a cache folder,** `PbfMapSource` and `ElevationTileSource`, as `DataFolder.cs` does. Without one, every start reads all elevation files in XYZ format completely.
- **At the start, call `PrepareAsync` of both.** It sorts the map and lists the elevation files, if that has not been done yet.
- **Then resolve one area at each place of interest,** before the first user comes. Near a lake, the first request reads the map around the whole lake, because the level of the water depends on its whole shore.

**The first request is slow again** after a restart, and at a lake or region not visited before. It can also happen at a known place when the map tiles have been dropped from memory; `PbfMapSource` keeps the ones used last.

## Known limits

- **Ramps, cuttings and underpasses have no vertical walls.** The ground is a grid of heights 1 m apart. A retaining wall becomes a slope of one to three metres in width. Where it faces the radar it appears as a bright strip or wedge.
- **The ground under a bridge is open only where the elevation data are.** Where they are closed above a tunnel, the ground runs across it.

## Credits

The program prints one line with the credits. Whoever shows the image shows that line with it. The map drawing holds OpenStreetMap data and stays under their licence, the ODbL.

The credit of the bare ground begins with "Datenquelle" in every language. The survey office prescribes the wording: "Die Namensnennung hat in folgender Weise zu erfolgen: „Datenquelle: LGL, www.lgl-bw.de, dl-de/by-2-0“".
