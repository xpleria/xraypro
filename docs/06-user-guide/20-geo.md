# Geo: real places from map and elevation files

classification: [ATTN-PUBLIC]

- **Scope:** How do I get real terrain, buildings and roads, and which duties come with the data?
- **Keywords:** Geo, OpenStreetMap, PBF, elevation, GeoTIFF, XYZ, GLO-30, DGM1, cache, height rules, bridges, licences, credits, ODbL
- **Status:** current
- **Updated:** 2026-12-26
- **Sources:** `src/Xpleria.Xraypro.Geo/Map/PbfMapSource.cs`, `src/Xpleria.Xraypro.Geo/Elevation/ElevationTileSource.cs`, `src/Xpleria.Xraypro.Geo/Elevation/ElevationTypes.cs`, `src/Xpleria.Xraypro.Geo/Scenes/GeoSceneSource.cs`, `samples/Xpleria.Xraypro.Sar.Demo/DataFolder.cs`

`Geo` reads an OpenStreetMap extract and elevation files and builds the scene from them: terrain, buildings, bridges, roads, land cover and water. SAR images, the ground picture of Ppi and the terrain for MTI come from here. It downloads nothing.

## Data

- **Map:** one `.osm.pbf` extract, for example from [Geofabrik](https://download.geofabrik.de/). Its nodes must be sorted by id, as such extracts usually are. Take one that reaches at least 0.25 degrees beyond your area; where a coast line is cut off, the sea is taken as land. An extract is cut along a border that is no rectangle: check that it reaches beyond the whole area, not only beyond its middle ([known limits](90-known-limits.md)).
- **Elevation:** a folder of GeoTIFF or XYZ tiles on one common grid, in degrees (WGS 84) or in one UTM zone. Bare ground gives the better picture. Copernicus GLO-30 covers almost the whole world, but it is a surface with roofs and trees, 30 m apart.

The [sample's page](../../samples/Xpleria.Xraypro.Sar.Demo/README.md) names the files for one German state.

## Example

```csharp
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Scenes;

CancellationToken ct = CancellationToken.None;

// The map, with the credit that its licence asks for.
var map = new PbfMapSource("data/region.osm.pbf", new SourceDescriptor(new DataCredit
{
    SourceId = "osm",
    AttributionText = "© OpenStreetMap contributors",
    LicenceName = "ODbL 1.0",
    LicenceUrl = new Uri("https://opendatacommons.org/licenses/odbl/1-0/"),
    DatasetUrl = new Uri("https://www.openstreetmap.org/copyright"),
    DatasetVersion = "2026-12-21",
    Duties = LicenceDuties.Attribution | LicenceDuties.ShareAlikeData,
}), "cache");

// A folder of elevation tiles. The descriptor says what is in them; the library does not guess.
const string Holders = "© DLR e.V. 2010-2014 and © Airbus Defence and Space GmbH 2014-2018 provided under COPERNICUS "
    + "by the European Union and ESA; all rights reserved";
var elevation = new ElevationTileSource("data/glo30", new ElevationDescriptor(
    new SourceDescriptor(new DataCredit
    {
        SourceId = "cop-dem-glo30",
        AttributionText = Holders + ".",
        AdaptedAttributionText = "produced using Copernicus WorldDEM-30 " + Holders,
        LicenceName = "Licence for Copernicus DEM instance COP-DEM-GLO-30-F",
        LicenceUrl = new Uri("https://documentation.dataspace.copernicus.eu/APIs/SentinelHub/Data/DEM/resources/license/License-COPDEM-30.pdf"),
        DatasetUrl = new Uri("https://dataspace.copernicus.eu/explore-data/data-collections/copernicus-contributing-missions/collections-description/COP-DEM"),
        DatasetVersion = "2021",
        Duties = LicenceDuties.Attribution | LicenceDuties.NoteChanges,
    }),
    Kind: ElevationKind.Surface, Crs: ElevationCrs.Wgs84, NativeSpacingMetres: 30,
    Datum: new VerticalDatum("EGM2008"), StandardErrorMetres: null), new ElevationCacheOptions("cache"));

// Once after the start: sort the map and list the tiles.
await map.PrepareAsync(ct);
await elevation.PrepareAsync(ct);

// The products take this object. Further elevation sources can follow in the list; the first that covers an area is used.
var scenes = new GeoSceneSource(map, [elevation], cacheFolder: "cache");

// A product asks for scenes by itself. This is how to look into one.
var area = new GeoQuad(new(48.002, 8.998), new(48.002, 9.002), new(47.998, 9.002), new(47.998, 8.998));
Scene scene = await scenes.GetSceneAsync(new SceneRequest
{
    Frame = new LocalFrame(new GeoPosition(48, 9, 0, VerticalReference.MeanSeaLevel)),
    RequestedArea = SceneFootprint.FromQuad(area),
    LoadedArea = GeoBounds.From(area.Corners),
    SmallestDetailMetres = 5,
    Time = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero),
}, ct);
Console.WriteLine($"{scene.Solids.Length} buildings; {scene.Credits.ToDisplayText()}");
```

`DatasetVersion` is yours to fill in: the date or edition of the files you downloaded. It goes into every product.

## Options you need

- **Cache folders.** Give one to `PbfMapSource`, `ElevationCacheOptions` and `GeoSceneSource`; they can share it. Without one, the whole map is held in memory, which suits small extracts only, and XYZ files are read again at every start.
- **The order of elevation sources.** The first one that covers the whole area is used; two are never mixed. Put bare ground first.
- **`ElevationKind`:** `Ground` for bare ground, `Surface` for heights with roofs and trees. A wrong value gives wrong buildings.
- **`SurfaceModelPolicy`,** for places that only a surface model covers: `EstimateGround` (default) takes roofs and trees out and puts the buildings of the map on the result. `UseWithoutObjects` takes the surface as it is. `Refuse` goes on to a further source in the list and fails if none is left. The setting of `GeoSceneSource` counts only for products that set none, which is SAR. MTI always uses a surface model as it is, and Ppi chooses by block length (30 m and more: as it is). So `Refuse` does not stop MTI or Ppi from using a surface model.
- **`props`:** trees and parked cars, from [World](30-world.md). Without it there are none.

## Heights that the map does not know

Few buildings in OpenStreetMap have a height. The library takes the first of these:

1. the tagged `height`;
2. the number of floors times 3 m (3.5 m for offices, shops and public buildings), plus the roof;
3. an estimate from type and footprint: a house has 2 floors, a garage 1, a church is 15 m high.

The deck of a bridge follows a mapped height if there is one. Otherwise it runs from bank to bank and rises over what it crosses: 4.5 m clear above a road (2.5 m above a foot or cycle path), 6 m above a railway, 3 m above water, as far as its greatest slope allows. Estimated values are marked in the scene. A notice names them for bridges only (`bridge.estimated`). For buildings the scene counts them (`SceneReport.BuildingHeights`), and of the products only SAR passes the counts on (`Info.BuildingHeights`).

## Duties that come with the data

This section names the duties; it is not legal advice.

- **Show the credits.** `ToDisplayText()` gives the line, from the texts you put into the `DataCredit`. Copy those texts from the publisher.
- **`Duties` is information for your program.** The library passes it on and enforces nothing.
- **OpenStreetMap is under the [ODbL](https://opendatacommons.org/licenses/odbl/1-0/).** Data derived from it can fall under the same licence when you pass it on.
- **Two questions are open:** how exported tracks of ground and maritime targets and raw Ppi spokes are classed under the ODbL, and whether the published height and bridge rules are enough for its section 4.6(b) when you publish images.
- **Until they are answered, avoid** passing on such tracks or spokes under terms of your own, and publishing images without the credit line and the version of the library, whose height and bridge rules were used. If you depend on the answer, ask a lawyer.

## Known limits

- **Preparing the map takes minutes, once.** An extract of 130 MB took 95 to 157 s in four measurements, on a PC shared with other work, 2026-12-26. The cache folder needs about nine times the size of the extract while it sorts, and about one and a half times afterwards.
- **XYZ files in degrees need about 11 decimals.** With fewer, their rounding can look like an uneven grid, and the file is refused. GeoTIFF has no such limit.
- **New files need a new source object.** The folder is listed once.
- **No vertical walls in the terrain.** Retaining walls and cuttings become slopes one to three metres wide on a 1 m grid.
- **Ground estimated from GLO-30** was 2.5 m off (root mean square) at the one place where it was measured, and it can be up to about 25 m too low on steep wooded hills, is too high under cover taller than 25 m, and is assumed deep in a large wood.
- **Folders with thousands of elevation files** have not been measured. The largest so far had 19.
- **The sea** lies at height 0; there are no tides. Where a river bank is missing in the map, the sea can reach too far inland.
- **Area is limited by one source:** if none covers all of it, the request fails with `DataUnavailableException`.
