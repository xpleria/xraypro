# Map data architecture

classification: [ATTN-PUBLIC]

- **Scope:** How does the library represent and read map data?
- **Keywords:** map, OpenStreetMap, PBF, layers, features, tags, cache, notices
- **Status:** current
- **Updated:** 2026-12-26
- **Sources:** `src/Xpleria.Xraypro.Core/MapData.cs` (the contract, in `Core`: `IMapSource`, `MapLayers`, `MapData` and feature types, `WaterBody`, `WaterKind`, `SourceDescriptor`); `src/Xpleria.Xraypro.Geo/Map/PbfMapSource.cs` (`PbfMapSource`); `src/Xpleria.Xraypro.Geo/Map/OsmFeatures.cs` (`OsmFeatures`); `src/Xpleria.Xraypro.Geo/Map/MapTagValues.cs` (`MapTagValues`); `src/Xpleria.Xraypro.Geo/Map/PbfReader.cs` (`PbfReader`)

## Data model

`IMapSource` exposes a `Descriptor` and `GetFeaturesAsync(bounds, layers, ct)`. Its contract asks for complete, uncut features touching the bounds. `MapLayers` is a flags enum: `None`, `Buildings`, `Roads`, `Bridges`, `Water`, `LandCover`, `Parking`, `Trees`, `WindPower` and `All`. (`MapData.cs`: `IMapSource`, `MapLayers`.)

`MapData` contains immutable arrays of buildings, ways, bridge outlines, areas, water bodies, points and coastline lines, plus credits and notices. Arrays default empty and credits to `CreditSet.None`; raw tags are not retained. `MapPolygon` has an outer ring and holes, without a repeated first point. (`MapData.cs`: `MapData`, `MapPolygon`.)

| Type | Contents |
| --- | --- |
| `MapBuilding` | ID, polygon, type, heights, floor counts, roof shape and dimensions, approximation flag and parts. Type defaults to `yes`; nullable measurements have no default value. |
| `MapWay` | ID, kind, class, line, width, lanes, bridge and tunnel flags, layer and physical height clearance. `MapWayKind`: `Road`, `Railway`, `Tram`, `Waterway`. |
| `MapBridgeOutline` | ID, polygon, optional height and layer. |
| `MapArea` | ID, polygon, surface class and kind: `LandCover`, `Square`, `Parking`, in that order. |
| `MapPoint` | ID, position, optional height, hub height and rotor diameter; kind is `Tree`, `WindTurbine` or `Windmill`. |

These are classes, with enums for kinds. Water uses `WaterBody`; coastlines are arrays of points. IDs produced by the reader have the form `osm:node/…`, `osm:way/…` or `osm:relation/…`. (`MapData.cs`: feature types; `OsmFeatures.cs`: `Reader.Id`, `Reader.AddArea`.)

## PBF source and selection

`PbfMapSource` takes a file, a source descriptor and an optional cache folder. The descriptor credit must have a dataset URL. `PrepareAsync` prepares the source; `GetFeaturesAsync` prepares it on demand. A missing file raises `DataUnavailableException`. The returned credits contain the descriptor's credit. (`PbfMapSource.cs`: constructor, `PrepareAsync`, `Prepare`, `Selected`.)

Preparation reads the header bounds and makes three passes: relevant relations and their member ways, relevant ways and their nodes, then required nodes and relevant tagged points. Relevance checks for the keys `building`, `building:part`, `highway`, `railway`, `waterway`, `water`, `natural`, `landuse`, `man_made`, `amenity` or `power`; conversion makes the narrower decisions below. Tiles span 0.02 degrees north by 0.03 degrees east. An object covering more than 16 tiles goes into a shared large-object tile. Each tile includes needed relation ways and way nodes, sorted by numeric ID. (`PbfMapSource.cs`: `Sort`, `Relevant`, `Tile`; `Extract.cs`.)

The library reads and writes the format itself (`PbfReader.cs`, `PbfWriter.cs`), extracts and stored tiles alike.

- **Read:** dense and plain nodes, blocks stored raw or with zlib, any granularity and offset, several groups in a block. Unknown fields, unknown block types and unknown optional features are skipped. Dates, versions and user names are not read.
- **Refused with a message that names the reason:** a required feature that is not supported (for example `HistoricalInformation`), another compression (lzma, lz4, zstd), and coordinates of nodes stored in the ways (`LocationsOnWays`). A file of the last kind can leave out the nodes that have no tags, and then the ordinary way of reading would lose every road and house.
- **Damaged files** (cut off, wrong lengths, indexes out of range, a checksum that does not fit, blocks over the limits of the format) are refused as a whole; no object is left out in silence. A file cut off exactly between two blocks cannot be told from a whole one, because the format does not say how many blocks follow.

All of these raise `DataUnavailableException` with `MayRetry` false.

With a cache folder the sort works on disk (`PbfMapSource.DiskSort.cs`: `SortInside`): every node is written to a temporary file of 16-byte records in id order, each way looks its nodes up there through a block cache of 256 MB and is appended to a spool file for each tile it reaches, and the tiles are built one at a time from the spools. What it holds in memory is the cache, the relevant relations, the boxes of their member ways, a batch of 64 MB of appends and one tile; the large-object tile is the largest and grows with the extract. Each temporary file is removed as soon as it has been used: the node and tag files after the ways, the member file after the relations, each spool when its tile is written. The cache folder needs free space for the most that exists at one time: the node, tag and member files with the spools, or the spools still waiting with the tiles already built. Measured on one regional extract of 130 MB: about 9 times its size at the most while sorting (1.1 GB, at the end of the ways) and about 1.5 times afterwards (0.2 GB of tiles, which are stored compressed). Whatever is left is removed after success, error and cancellation, and the next sort removes what a crashed one left. The nodes of the extract must be sorted by id, as regional extracts usually are (`osmium sort` does it); an unsorted file is refused. Coordinates are kept in steps of 1e-7 degrees, the usual step of a PBF file; finer ones are rounded.

Water objects (a `waterway` or `water` tag, `natural=water`, `coastline` or `wetland`, `landuse=reservoir` or `basin`, and the member ways of such relations) are written a second time into water tiles (`w-`, with their own large-object tile). A request for `MapLayers.Water` alone reads only those, so its notices cover water objects only. The water tiles add their own size to the disk space.

Without a cache folder, everything is sorted and held in memory, which suits small extracts only. A disk cache is keyed by source ID, dataset version, full file name, file length, last-write time and format version; it stores tiles, header bounds and credit. It is written in a temporary folder and moved into place when complete. Concurrent callers share preparation; cancellation stops it when no callers are waiting, and a failed or cancelled preparation can be retried. (`PbfMapSource.cs`: `Prepare`, `PreparedAsync`.)

Requests load intersecting tile keys and the large-object tile, then load more tiles for the extents of selected building outlines so their parts can be found. A box needing over 1,000,000 tiles raises `RequestTooLargeException`; bounds crossing 180 degrees are split. Selection of lines and polygons uses bounding-box overlap, not exact intersection; points use bounds containment. Returned geometry is not clipped. (`PbfMapSource.cs`: `Features`, `AddKeys`, `Boxes`, `Touches`.)

Buildings use `Buildings`; roads and railways use `Roads`; waterway lines, water bodies and coastlines use `Water`. `Bridges` also selects bridge-flagged ways and bridge outlines. Squares use `Roads`, parking uses `Parking`, other areas use `LandCover`; trees and other points use `Trees` and `WindPower` respectively. Features are sorted by ID using ordinal string order, including building parts and coastlines before their IDs are removed. (`PbfMapSource.cs`: `Selected`; `OsmFeatures.cs`: `Reader.Read`.)

**The sea and the extract:** take an extract that reaches at least one cell of 0.25 degrees beyond the area of interest. A cell of the sea grid in which a coast line is cut off is taken as land as a whole.

**Small tile sets:** water objects, and apart from them the ways and relations tagged `highway` or `railway`, are kept a second time in tiles of their own (`w-`, `r-`). A request for only `Water` or only `Roads` reads those.

## Reading rules

The reader accepts area ways and relevant `type=multipolygon` relations. It joins outer and inner way segments into rings, assigns holes to containing outer rings, and avoids a duplicate outer way when its meaning matches the relation. A feature can produce more than one output type. (`OsmFeatures.cs`: `Reader.Read`, `RelationPolygons`, `Assemble`, `AddArea`.)

| Tags | Result |
| --- | --- |
| `building` or `building:part`, except `no`, `false` or `0`; or `man_made=windmill` | Building or part. Parts contained by an outline are assigned to the first outline in ordinal ID order; an unassigned part remains a top-level building. A part of type `yes` inherits its outline's type. |
| `waterway=riverbank` or `water=river/canal/stream/ditch/rapids` | River water body. |
| `natural=water`, `landuse=reservoir/basin`, `waterway=dock`, or `natural=wetland` with `wetland=tidalflat` | Standing water body, unless the river rule matched first. |
| `man_made=bridge` | Bridge outline, with `height` and `layer`. |
| `amenity=parking` | Parking area, if open at ground level: `parking` absent, `surface`, `street_side`, `lane` or `layby`; not `location=underground`, no negative `layer`. Others give no parking area. |
| `highway` with `area=yes` | Square. |
| `landuse=forest`, or `natural=wood` | Tree land cover. |
| `landuse=grass/meadow/farmland/orchard/vineyard/recreation_ground`, or `natural=grassland/scrub` | Vegetation land cover. |
| `landuse=residential/commercial/industrial` | Built-up land cover. |
| `landuse=construction/brownfield/quarry`, or `natural=sand/bare_rock/beach` | Soil land cover. |
| `highway` without `area=yes` | Road line; takes precedence over railway and waterway. |
| `railway=rail/light_rail/narrow_gauge/tram` | Railway line, or tram for `tram`; takes precedence over waterway. |
| `waterway=stream/river/canal/ditch` | Waterway line. |
| `natural=coastline` | Coastline line. |
| Node `natural=tree`; `power=generator` and `generator:source=wind`; or `man_made=windmill` | Tree, wind turbine or windmill point, respectively, in that precedence order. |

For parking and squares the default surface is `UnknownGround`. Recognised `surface` values override the default or land-cover class: `asphalt` is Asphalt; `concrete` and `concrete:plates` are Concrete; `grass` is Vegetation; `dirt`, `earth`, `ground`, `gravel` and `sand` are Soil. Unrecognised land-use values alone do not produce a land-cover area. (`OsmFeatures.cs`: `AreaClass`.)

Buildings read `height`, `min_height`, `building:levels`, `building:min_level`, and `roof:shape/height/angle/direction/levels`. Roof shapes `flat`, `gabled`, `hipped`, `pyramidal` and `skillion` map directly. `half-hipped`, `gambrel` and `mansard` approximate to hipped; `dome`, `onion`, `round` and `cone` to pyramidal; `saltbox` to gabled. Unknown shapes are omitted. If minimum height is at least total height, total height is omitted. (`OsmFeatures.cs`: `Building`.)

Ways read `width`, `lanes`, `bridge`, `tunnel`, `layer` and `maxheight:physical`. Bridge and tunnel are true for any present value except `no`, `false` and `0`; missing or invalid layer defaults to 1 for a bridge, otherwise 0. Points read `height`, `height:hub` and `rotor:diameter`. (`OsmFeatures.cs`: `AddWay`, `AddPoint`.)

Heights accept invariant decimal metres, optionally followed by `m`, or feet and inches such as `5'6"` with inches below 12. They must be positive and at most 1000 metres, except `min_height` and `roof:height` also allow zero. Floor and lane counts are whole numbers up to 200; `building:min_level` and `roof:levels` allow zero, the others start at 1. Layer is a signed integer. Roof angle is greater than 0 and below 80; direction is at least 0 and below 360. Missing values are not invalid. (`MapTagValues.cs`: `Height`, `Levels`; `OsmFeatures.cs`: `Integer`, `Number`, `Building`.)

## Geometry and notices

Coordinates must be finite and within latitude −90 to 90 and longitude −180 to 180; lines need at least two valid nodes. Rings need at least three distinct points. Non-water open rings are omitted. An open water outer ring can be closed along the shorter path on the PBF header box boundary when both ends lie on it; otherwise it is omitted. The header may have no box. (`OsmFeatures.cs`: `Point`, `TryLine`, `FinishRing`, `CloseAtBox`; `PbfReader.cs`: `Bounds`.)

- `map.tag.invalid`: a supplied tag value cannot be read or is out of range, an unknown roof shape, or total height is not above minimum height.
- `map.geometry.invalid`: geometry cannot be read, including missing nodes, invalid rings or an unassigned relation hole.
- `map.water.open.<feature-id>`: a water outline cannot be closed; the notice text includes its name when present.

Notices are collected while converting loaded objects, before layer and bounds selection, so they are not limited to returned features. Unsupported tags and feature types are not returned; missing tags alone do not produce invalid-tag notices. (`OsmFeatures.cs`: `Invalid`, `Broken`, `MissingWater`, `Read`; `MapTagValues.cs`: `Height`, `Levels`; `PbfMapSource.cs`: `Features`, `Selected`.)

**Stored water levels.** `GeoSceneSource` takes an optional cache folder. The level of each standing water body found from an `ElevationTileSource` is written to `water-levels/` there, one small file, under a key of the source, its dataset version, the folder of the elevation files and each of them with size and time, and the outlines of the body and of the water beside it. A changed or added elevation file gives a new key. Other elevation sources cannot say what their heights depend on, so their levels are kept in memory only. Old files are never removed; the folder may be deleted at any time.
