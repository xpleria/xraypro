# Radar image from the command line

classification: [ATTN-PUBLIC]

- **Scope:** How do I make a radar image of a real place with this sample, and what does it write?
- **Keywords:** sample, command line, SAR, OpenStreetMap, DGM1, GLO-30, PNG, credits, series
- **Status:** active
- **Updated:** 2026-12-22
- **Sources:** [Program.cs](Program.cs)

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

- **`image.png`:** the image, with the credits in its text fields.
- **`image.info.json`:** time, seeds, credits, notices, and where the building heights come from.
- **`image.placement.json`:** the corners, the size and the series. Pass it with `--series` to make an adjoining image that matches.
- **`map.svg`, if asked for:** the map of the same area in the same pixels. Higher ground and everything that stands on the ground appear nearer to the radar in the image than on the map.

## Credits

The program prints one line with the credits. Whoever shows the image shows that line with it. The map drawing holds OpenStreetMap data and stays under their licence, the ODbL.
