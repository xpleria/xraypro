# Data sources, heights and credits

classification: [ATTN-PUBLIC]

- **Scope:** How do map, elevation and building data enter the library, with their type, origin and licence?
- **Keywords:** OSM, elevation, ground model, surface model, DGM1, GLO-30, building height, roof, origin, estimate, licence, attribution, credits, cache
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [requirements](../../../../docs/02-requirements.md); [note 41](../41-radar-products-data-sources.md) for licences, datums and data properties; [progress, "Findings that shape the design"](../30-radar-products-progress.md); OpenStreetMap wiki, linked in place, read 2026-12-22

Approved on 2026-12-22. Licence statements here come from [note 41](../41-radar-products-data-sources.md) and are a reading, not legal advice.

## Sources are parts the application plugs in

The map contract (`IMapSource`, `MapLayers`, `MapData` and its feature types, `WaterBody`, `WaterKind`, `SourceDescriptor`) lives in `Core`, because `World` uses it too. Readers and rules stay in `Geo`.

```csharp
public sealed record SourceDescriptor(DataCredit Credit) {      // the credit as if the data were unchanged
    public string Id => Credit.SourceId;
}

public interface IMapSource {
    SourceDescriptor Descriptor { get; }
    ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct);
}

public interface IElevationSource {
    ElevationDescriptor Descriptor { get; }
    ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct);
}
```

- `MapData` holds typed features (buildings and building parts, roads, bridges, water, land cover, trees, car parks, wind turbines, windmills), not raw tags. Each has a stable `FeatureId`, for example `osm:way/123`. Tag reading happens in one place in `Geo`.
- Sources can be layered by coverage: the detailed ground model where it exists, the worldwide one elsewhere. One scene takes its terrain from a single source: the first that covers the area. See "Vertical datums" for the reason. What "covers" means at a lakeshore or a state border, how gaps are filled and how water gets its level is defined in [35-height-and-terrain-rules.md](35-height-and-terrain-rules.md). An application can also name the source that must be used; the request then fails instead of falling back.
- **Spacing:** a source may answer with whole blocks of its cells averaged, so that a wide picture need not hold every metre. Block edges lie at fixed multiples in the source's own system, never at the edge of the request; the answer is at most as coarse as asked for. A block is valid if at least half of its cells are.
- **Horizontal system:** each elevation source states it, as WGS 84 degrees or a UTM zone. ETRS89 is treated as WGS 84; the two differ by less than about 1 m, which is a known limit.
- The library opens no network connection unless the application configures a source that needs one, with the application's own `HttpClient`.

## Ground model or surface model

A surface model contains part of each building's height. A building placed on it is counted twice in part. The type system prevents this, not a comment:

```csharp
public enum ElevationKind { Ground = 1, Surface = 2 }   // no default; 0 is refused

public sealed record ElevationDescriptor(
    SourceDescriptor Source, ElevationKind Kind,
    double NativeSpacingMetres, VerticalDatum Datum, double? StandardErrorMetres);

public sealed record VerticalDatum(string Name);          // "DHHN2016", "EGM2008"; required
```

- `IElevationSource` returns an `ElevationGrid`, which knows its kind.
- `Scene.Terrain` is a `TerrainGrid`, which is either a `GroundGrid` or a `SurfaceGrid`. A scene that contains buildings on a `SurfaceGrid` cannot be created: `Scene.Create` is the only way to make one and refuses it (see [20-shared-types.md](20-shared-types.md)).
- From elevation data only `TerrainBuilder` in `Geo` makes the grid of a scene. It makes a `GroundGrid` from a ground model, or from a surface model through `GroundEstimator`, which marks the result as estimated; otherwise a surface model becomes a `SurfaceGrid`. For scenes built by hand there is `GroundGrid.Create`; there the caller answers for the heights being ground.
- `ElevationGrid`, `IElevationSource` and `TerrainBuilder` are written in slice S6, together with the first reader; `GroundEstimator` in slice G1; `IMapSource` and `MapData` in slice S7.
- Building base heights are read only from a `GroundGrid`.

`SurfaceModelPolicy` says what happens where only a surface model exists. The application sets a default in `Geo`; each `SceneRequest` can override it:

| `SurfaceModelPolicy` | Effect |
| --- | --- |
| `EstimateGround` (default, decided) | Remove object heights, add buildings on the estimate, add the notice `ground.estimated-from-surface` |
| `Refuse` | Fail with `DataUnavailableException` |
| `UseWithoutObjects` | Use the surface as it is and add no buildings; a coarse picture for wide areas |

**Why this default.** `Refuse` is the most honest, but leaves no SAR image outside places with a ground model. `UseWithoutObjects` counts nothing twice, but a 30 m grid shows no single building, so the shadows that make a city image are missing. `EstimateGround` keeps buildings and shadows and moves the error into the ground height, where it is marked. **It may differ by product.** For a wide PPI picture the surface itself is the better choice than estimated ground with mean town heights on top, so `Ppi` asks for `UseWithoutObjects` when its blocks are 30 m or longer (see [60-weather-mti-ppi.md](60-weather-mti-ppi.md)).

A fourth way, placing buildings at full height on the surface, is the error itself and is not offered.

The estimator ignores cells touched by buildings and woodland and fills them from the surrounding open cells. The full rule and its test are in [35-height-and-terrain-rules.md](35-height-and-terrain-rules.md). It is weak in dense towns, where a 30 m cell seldom sees open ground, and must never be described as a real ground model.

### Vertical datums

DGM1 heights refer to DHHN2016, GLO-30 heights to EGM2008. Joined without conversion they would leave a step at the seam that looks like terrain.

- The datum belongs to the `ElevationGrid` and passes to the `Scene` and the product.
- Combining two grids, or subtracting one from the other, throws if their datums differ.
- An application that needs a seam configures an `IVerticalTransform` for that pair. The first version ships none, so each scene uses one source.

## Building heights and roofs

At the test place 2 of 4942 mapped buildings have a `height` tag and 769 only a level count, so estimates are the normal case, not the exception.

Every attribute carries its origin:

```csharp
public enum ValueOrigin { Tagged = 1, Surveyed = 2, DerivedFromLevels = 3, Estimated = 4 }   // 0 is refused

public readonly record struct Sourced<T>(
    T Value, ValueOrigin Origin, string Method, string SourceId, double? StandardError);

public sealed record HeightShares(int Tagged, int Surveyed, int FromLevels, int Estimated);

public sealed record BuildingShape {
    public Sourced<double>?    HeightMetres { get; init; }
    public Sourced<double>?    MinimumHeightMetres { get; init; }  // for raised parts
    public Sourced<RoofShape>? Roof { get; init; }
}

public interface IBuildingShapeSource {
    SourceDescriptor Descriptor { get; }
    ValueTask<IReadOnlyDictionary<FeatureId, BuildingShape>> GetShapesAsync(
        IReadOnlyList<Building> buildings, CancellationToken ct);
}
```

`Geo` asks an ordered list of these sources. For each attribute separately, the first one with an answer wins, so a height may come from one source and the roof from another.

| Order | Source | Origin | First version |
| --- | --- | --- | --- |
| 1 | OSM `height`, `min_height`, roof tags | `Tagged` | yes |
| 2 | A further height source, such as a city model or a fine surface model minus the ground model | `Surveyed` | place in the list only |
| 3 | OSM `building:levels` times a floor height by building type, plus a roof allowance (OSM levels exclude the roof) | `DerivedFromLevels` | yes |
| 4 | Estimate from building type and footprint area | `Estimated` | yes |

- OSM stays the authority: a further source fills gaps but never overrides a tagged value. The list order expresses this, and it is configurable.
- Step 4 always answers, so every building has a height. It uses no seed, so a town looks the same in every simulation. The full rule is in [35-height-and-terrain-rules.md](35-height-and-terrain-rules.md).
- `Method` names the rule and its version, for example `height/1`. A changed rule gets a new version, so an old image still says how its heights came about.
- `HeightShares` counts the buildings by origin. It is part of the `SceneReport` and of the `ProductInfo`, so an application can show the shares; the notice `heights.estimated` points to it. An individual building can be looked up in the `Scene`.
- **Where a building stands:** OSM defines a building's height from the lowest point where it meets the terrain to its top edge, roof included ([Key:height](https://wiki.openstreetmap.org/wiki/Key:height)). So the base is the lowest ground height under the footprint and the top is base plus height. The walls reach down to the ground everywhere, except for raised parts, which end at their underside. All parts of one building share the base of its outline.

## Credits

```csharp
public sealed record DataCredit {
    public required string SourceId { get; init; }          // "osm", "dgm1-bw", ...
    public required string AttributionText { get; init; }   // exactly as the publisher asks
    public string? AdaptedAttributionText { get; init; }    // if the publisher sets another text for changed data
    public string? ChangeNote { get; init; }                // what was changed; null means unchanged
    public string? RedistributionNotice { get; init; }      // needed when the data themselves are passed on
    public required string LicenceName { get; init; }
    public required Uri LicenceUrl { get; init; }
    public Uri? DatasetUrl { get; init; }                   // where the data can be found; the library's own readers always fill it
    public required string DatasetVersion { get; init; }    // date or edition of the data
    public required LicenceDuties Duties { get; init; }     // flags: Attribution, ShareAlikeData, NoteChanges
}
```

The required texts differ, which is why they are data and not code:

| Source | Unchanged | Changed |
| --- | --- | --- |
| OSM | © OpenStreetMap contributors, with a link to the licence | Same |
| DGM1 | Datenquelle: LGL, www.lgl-bw.de, dl-de/by-2-0 | Same, with the change marked |
| GLO-30 | The publisher's notice for original data | A different notice for adapted data; passing on the elevation data also needs a liability sentence |

Resampling, cutting out and estimating ground all count as changes here. The step that makes the change sets `ChangeNote`; the display text then uses the adapted wording. If one source enters a product both changed and unchanged, the changed form is kept. If two credits for the same source, version and licence differ in their duties or change notes, the set keeps all duties and all notes; slice S6 adds that.

A `CreditSet` is an immutable set without duplicates. Loading data creates a credit, combining data unites the sets, and every product holds the union of everything that went into it.

**How the credits stay with an image**

1. `SarImage` cannot be constructed without a `CreditSet`.
2. Every file writer in the library writes the credits into the file: PNG text fields, and the matching field of any other format. There is no switch to turn that off.
3. `CreditSet.ToDisplayText()` gives the line that a frontend shows beside the image. OSM asks for a credit visible with the image, so the metadata in the file alone are not enough. An option draws the line into a margin below the picture.
4. The raw pixels are accessible, so an application can drop the credits. The guide has to say what the user then owes.

**Keeping licences apart.** Some licences treat an image differently from a database made out of the data. So the design avoids creating merged databases by accident:

- Each source has its own cache. Data from two sources are never merged into one stored file.
- `Sourced<T>` keeps the source of each value even after combination, so any export can be separated again.
- **No map data in exported products.** Plots, tracks and spokes contain no `FeatureId`, road name or road geometry, and track numbers are not derived from map identities. `Scene` does contain them; it is an object inside the application, not a product.
- MTI tracks on OSM roads and PPI spokes carry the OSM credit like an image does. Dense tracks or raw spokes could still reveal map geometry; their licence class is open.
- **The height rule is published and repeatable.** ODbL section 4.6(b) accepts the method of the alterations in place of the altered database. A documented rule with a version may therefore meet the duty for public images with estimated heights. This is a reading, not settled.

## Height bounds before loading

`ISceneSource.GetHeightExtentAsync` needs the lowest and highest height of an area before its terrain is built. An elevation source that knows them, for example from the index of its tiles, states them through the optional interface `IElevationExtentSource`. For any other source the grid is loaded, with the same spacing as the terrain: a coarser one is averaged and would hide peaks. It is loaded piece by piece, and only the extremes are kept.

**The question can cover 100 km** (see [50-sar-pipeline.md](50-sar-pipeline.md)), so the library's own sources answer it from stored extremes:

- **`ElevationTileSource`** implements `IElevationExtentSource`. It keeps the lowest and the highest cell for fixed blocks of each file (start value: 1 km), found once and stored in the cache folder.
- **`PbfMapSource`** keeps, for each of its tiles, the greatest height above ground that any object in it can reach, and the ground range of its water bodies' levels is taken from the ground's extremes. No objects are read for the answer.
- **Props** state one greatest height for all their kinds.
- **Goal (start value):** below 1 s for 100 x 100 km once the extremes are stored.

 The bounds include the 1 km from which missing ground is filled, and the whole shore of every water body that touches this area. If several sources could answer the request, the bounds cover all of them.

Decided for the offline sources:

- **Ground of shores and decks.** The level of a water body and the height of a deck depend on ground outside the asked area. It counts block by block (about 1 km), not as one box, since the box of a large lake holds mountains far from its shore. For each body the sort keeps the blocks within 300 m of its shore and holes; for each deck and bridge outline those within 160 m of its line. Decks whose boxes meet one already taken are taken too, again and again.
- **Summaries.** One for the small objects of each tile, one for each large object, filtered by its box: box, greatest height above ground, blocks. No object is read for an answer. Where a rule can lift something higher than its own height (a deck over what it crosses, a roof), the summary holds the upper bound of the rule.
- **Ground files.** The lowest and highest cell of each 1 km block of a file, stored in the cache folder under the path, size and time of the file.
- **Props.** A source may implement `IPropExtentSource`: greatest height above ground, and greatest top above sea level of a prop that states its own base. Any other source is asked for all props of the area.
- **Other map sources** are read as before.
- **Limit.** A body with no height within 200 m of its shore takes its level from cells inside it. Those cells are not in the stored blocks, so its level may lie outside the bounds.

## Cache

- An application-supplied folder; nothing is written elsewhere. Without a folder the cache is in memory only.
- The key is source, dataset version, tile and format version. Next to the data lies its credit, so cached data never loses its licence.
- A tile is loaded once, however many requests wait for it. Cancelling one request does not cancel the load for the others; the load stops when nobody waits any more.
- The memory part has a size limit in bytes and drops the least recently used tiles.
- Loaded tiles are immutable and shared between requests.
- A dataset version stays fixed while the application runs. New data arrive by an explicit refresh, never in the middle of a series of requests, which would break repeatability.

The map source keeps its parsed tiles in this way: a limit of 256 MB (settable, 0 = off) of estimated object bytes, the least recently used tile dropped first. Cached tiles are not changed. Tiles that are missing are parsed with at most four threads. The readers of the format are used again from tile to tile: a new one prepares its types anew, about 25 ms of processor time each, and for the 644 water tiles of a wide picture that was 14.8 of 15 s (measured 2026-12-23). A request holds only the objects that its layers can show, with the member ways and nodes they need, and drops the rest tile by tile: all objects of 100 x 100 km took about 2.3 GB (measured 2026-12-23), most of them houses and roads that a wide picture does not ask for.

## Reading the files

- **Map:** a regional extract in PBF format. It is not sorted by place, so the first use reads it once completely and sorts the needed features into tiles in the cache folder. Later requests read tiles only. A tile holds every feature that touches it, complete and not cut.
- **Elevation:** a folder of tiles, unpacked, as **GeoTIFF** or as **XYZ text** (one line per point: east, north, height). DGM1 of the test place is delivered as XYZ, GLO-30 as GeoTIFF. Position, spacing and the value for "no data" come from each file; an XYZ tile must be a complete or gappy regular grid, a point missing from it has no data, and a missing tile is missing data, never height 0. The horizontal system of an XYZ tile comes from the descriptor, because the file does not state it. Text is slow to read, so the cache keeps the grid in binary form. Kind and vertical datum come from the application's `ElevationDescriptor`, because files often do not state them; if a file does and it differs, loading fails.
- **Nothing depends on the requested area.** Heights, bases, water levels and estimated ground come from whole objects or fixed tiles, so neighbouring requests agree (see [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md)).
- **Resampling** to the scene's grid is bilinear and counts as a change for the credits. If one of the four cells has no data, so does the result. Gaps are therefore filled first, in the source's own grid.
- Unknown or malformed tags are skipped and counted in a notice, never guessed.

The licence questions that stay open are listed in [90-choices-and-risks.md](90-choices-and-risks.md).
