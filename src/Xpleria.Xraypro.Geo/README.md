# Xpleria.Xraypro.Geo

[//]: # (
classification: [ATTN-PUBLIC]
)

Reads an OpenStreetMap extract and elevation files (GeoTIFF or XYZ) and builds a scene from them: terrain, buildings, bridges, roads, land cover and water. The radar images of `Sar`, the ground picture of `Ppi` and the terrain for `Mti` can come from here.

**It downloads nothing.** You bring the files. The [guide](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/20-geo.md) says which ones, where to get them and how to load them, with a complete example.

It is one module of [Xraypro](https://github.com/xpleria/xraypro), a C# library that simulates the products of an airborne radar.

## Install

```text
dotnet add package Xpleria.Xraypro.Geo
```

It runs on .NET 8 and .NET 10, on Windows and Linux.

## Credits

**Map and elevation data have licences of their own, and those reach the results.** Every product carries the credits of its data in `Info.Credits`. Show them with the product; `ToDisplayText()` gives the line. OpenStreetMap data is under the ODbL, which can also bind data that you derive from it and pass on.

## More

- [Guide to this module](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/20-geo.md) and [all pages of the guide](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/00-user-guide-index.md)
- [Known limits](https://github.com/xpleria/xraypro/blob/v0.2.1/docs/06-user-guide/90-known-limits.md)
- [Changes](https://github.com/xpleria/xraypro/blob/v0.2.1/CHANGELOG.md)
- Questions and faults: [issues on GitHub](https://github.com/xpleria/xraypro/issues)

**It is not a measuring instrument.** Echo strengths, targets and weather are invented. Do not use the results for navigation, safety or the design of a radar.

Licence: [MIT](https://github.com/xpleria/xraypro/blob/v0.2.1/LICENSE). This module uses the package BitMiracle.LibTiff.NET; its licence is in `THIRD-PARTY-NOTICES.md` in this package.
