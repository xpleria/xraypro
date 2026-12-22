# Data sources, heights and credits

classification: [ATTN-PUBLIC]

- **Scope:** How do map, elevation and building data enter the library, with their type, origin and licence?
- **Keywords:** OSM, elevation, ground model, surface model, DGM1, GLO-30, building height, roof, origin, estimate, licence, attribution, credits, cache
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [requirements](../../../../docs/02-requirements.md); [progress, "Findings that shape the design"](../30-radar-products-progress.md); OpenStreetMap wiki, linked in place, read 2026-12-22

Proposed. What each licence demands is decided by the data-source note. This page only makes sure the library can comply.

## Sources are parts the application plugs in

```csharp
public interface IMapSource {
    SourceDescriptor Descriptor { get; }
    ValueTask<MapData> GetFeaturesAsync(GeoBounds bounds, MapLayers layers, CancellationToken ct);
}

public interface IElevationSource {
    ElevationDescriptor Descriptor { get; }
    ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct);
}
```

- `MapData` holds typed features (buildings and building parts, roads, bridges, water, land cover, trees, car parks, wind turbines), not raw tags. Each has a stable `FeatureId`, for example `osm:way/123`. Tag reading happens in one place in `Geo`.
- Sources can be layered by coverage: the detailed ground model where it exists, the worldwide one elsewhere. A product that used both credits both.
- The library opens no network connection unless the application configures a source that needs one, with the application's own `HttpClient`.

## Ground model or surface model

A surface model contains part of each building's height. A building placed on it is counted twice in part. The type system prevents this, not a comment:

```csharp
public enum ElevationKind { Ground = 1, Surface = 2 }   // no default; 0 is refused

public sealed record ElevationDescriptor(
    SourceDescriptor Source, ElevationKind Kind,
    double NativeSpacingMetres, string VerticalDatum, double? StandardErrorMetres);
```

- `IElevationSource` returns an `ElevationGrid`, which knows its kind.
- `Scene.Terrain` is a `TerrainGrid`, which is either a `GroundGrid` or a `SurfaceGrid`. A scene that contains buildings on a `SurfaceGrid` cannot be constructed.
- There are two ways to obtain a `GroundGrid`: `GroundGrid.From(grid)`, which throws for a surface model, and `GroundEstimator`, which derives ground from a surface model and marks the result as estimated.
- Building base heights are read only from a `GroundGrid`.

`Geo` takes a policy for places where only a surface model exists:

| `SurfaceModelPolicy` | Effect |
| --- | --- |
| `EstimateGround` (proposed default) | Remove object heights, add buildings on the estimate, add the notice `ground.estimated-from-surface` |
| `Refuse` | Fail with `DataUnavailableException` |
| `UseWithoutObjects` | Use the surface as it is and add no buildings; a coarse picture for wide areas |

The estimator starts simple: ignore the cells touched by building footprints and woodland, and fill them from the surrounding open cells. That is weak in dense towns, where a 30 m cell seldom sees open ground. Its error is therefore tested against a synthetic town with known ground (see [80-testing.md](80-testing.md)), and the published methods are weighed in part B. It must never be described as a real ground model.

## Building heights and roofs

At the test place 2 of 4942 mapped buildings have a `height` tag and 769 only a level count, so estimates are the normal case, not the exception.

Every attribute carries its origin:

```csharp
public enum ValueOrigin { Tagged, Surveyed, DerivedFromLevels, Estimated }

public readonly record struct Sourced<T>(
    T Value, ValueOrigin Origin, string SourceId, double? StandardError);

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
| 3 | OSM `building:levels` times a storey height | `DerivedFromLevels` | yes |
| 4 | Estimate from building type and footprint area | `Estimated` | yes |

- OSM stays the authority: a further source fills gaps but never overrides a tagged value. The list order expresses this, and it is configurable.
- Step 4 always answers, so every building has a height. It is repeatable, because any variation is drawn from the seed and the building's `FeatureId`.
- `SceneReport` counts the buildings by origin, and the product carries the counts as the notice `heights.estimated`. An individual building can be looked up in the `Scene`.
- **Where a building stands:** OSM defines a building's height from the lowest point where it meets the terrain to its top edge, roof included ([Key:height](https://wiki.openstreetmap.org/wiki/Key:height)). So the base is the lowest ground height under the footprint, the top is base plus height, and the walls reach down to the ground everywhere.

## Credits

```csharp
public sealed record DataCredit {
    public required string SourceId { get; init; }          // "osm", "dgm1-bw", ...
    public required string AttributionText { get; init; }   // exactly as the publisher asks
    public required string LicenceName { get; init; }
    public required Uri LicenceUrl { get; init; }
    public required string DatasetVersion { get; init; }    // date or edition of the data
    public required LicenceDuties Duties { get; init; }     // flags: Attribution, ShareAlikeData, NoteChanges
}
```

A `CreditSet` is an immutable set without duplicates. Loading data creates a credit, combining data unites the sets, and every product holds the union of everything that went into it.

**How the credits stay with an image**

1. `SarImage` cannot be constructed without a `CreditSet`.
2. Every file writer in the library writes the credits into the file: PNG text fields, and the matching field of any other format. There is no switch to turn that off.
3. `CreditSet.ToDisplayText()` gives the line that a frontend shows beside the image. Whether metadata is enough or a visible line is required is a licence question for the note. An option to draw the line into the picture's margin is included either way.
4. The raw pixels are accessible, so an application can drop the credits. The guide has to say what the user then owes.

**Keeping licences apart.** Some licences treat an image differently from a database made out of the data. So the design avoids creating merged databases by accident:

- Each source has its own cache. Data from two sources are never merged into one stored file.
- `Sourced<T>` keeps the source of each value even after combination, so any export can be separated again.
- MTI tracks on OSM roads, and exported scenes, carry the OSM credit like an image does. Whether they carry more duties is for the note.

## Cache

- An application-supplied folder; nothing is written elsewhere. Without a folder the cache is in memory only.
- The key is source, dataset version, tile and format version. Next to the data lies its credit, so cached data never loses its licence.
- A tile is loaded once, however many requests wait for it. Cancelling one request does not cancel the load for the others; the load stops when nobody waits any more.
- The memory part has a size limit in bytes and drops the least recently used tiles.
- Loaded tiles are immutable and shared between requests.
- A dataset version stays fixed while the application runs. New data arrive by an explicit refresh, never in the middle of a series of requests, which would break repeatability.

## Left for part B

- The licence duties per output, the exact attribution texts, and commercial use of both elevation sources.
- How OSM data are obtained, tag definitions in full, tile sizes and formats.
- Storey height, the estimate by type and area, and their errors.
- The method of `GroundEstimator`.
