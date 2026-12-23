# Shared types, frames and request conventions

classification: [ATTN-PUBLIC]

- **Scope:** Which types, coordinate frames, units and request conventions do all modules share?
- **Keywords:** Core, WGS84, ENU, vertical datum, units, sector, polygon, spoke, request inputs, slant range, swath width, credits, provenance
- **Status:** forge: active
- **Updated:** 2026-12-23
- **Sources:** [requirements](../../../../docs/02-requirements.md); [plan, step 2](../20-radar-products-plan.md); [note 43](../43-radar-products-radar-formats.md), "Request terminology"; arithmetic on this page

Approved on 2026-12-22.

## Units

SI units and degrees, as plain `double` values with the unit in the name: `SlantRangeMetres`, `AzimuthDegrees`. The types go to a web frontend as JSON, where a unit wrapper would be lost but a name survives. Angles are radians only inside the computing code.

- **Azimuth:** clockwise from true north, 0 up to but not including 360.
- **Elevation angle:** up from the local horizontal at the radar; negative looks down.
- **Time:** `DateTimeOffset`, UTC.

## Coordinate frames

| Frame | Type | Used for |
| --- | --- | --- |
| Geographic, WGS84 | `GeoPoint`, `GeoPosition` (`double`) | Every public input and output |
| Earth-centred | internal (`double`) | Conversion only |
| Local east, north, up | `LocalFrame` with an origin; `double` for sensors, `float` for scene geometry | Scenes, ray tracing, visibility |
| Radar polar | range, azimuth, elevation angle | Spokes, plots |
| Image | row and column, through `ImageGrid` | SAR images |

- **Curvature is handled by the conversion.** A radar position is converted through the Earth-centred frame into the local frame of the area. The Earth drops 196 m below the tangent plane at 50 km and 785 m at 100 km (distance squared over twice the radius), which a flat-map conversion would miss.
- **Precision:** a `float` resolves about 1 mm up to 16 km from the origin and 2 mm beyond. The scenes of SAR images stay close to that; wide margins can lead a little beyond, which does no harm. PPI scenes reach 50 km and more, where the step is 4 mm; that is far below a PPI block, so it does no harm there. The radar can be 100 km away, so its position and all ranges are `double`.
- **Hand-built scenes** may be given directly in a local frame. Known-answer tests then have exact flat geometry with no geodesy in between.
- Areas that touch latitudes beyond 85 degrees are refused. Areas across the 180 degree meridian work, because computing happens in local frames.

### Heights

A height without its reference is a bug waiting to happen: heights above the ellipsoid and above sea level differ by tens of metres in many places.

```csharp
public enum VerticalReference { Ellipsoid = 1, MeanSeaLevel = 2 }   // 0 is refused
public readonly record struct GeoPosition(
    double LatitudeDegrees, double LongitudeDegrees,
    double HeightMetres, VerticalReference Reference);
```

- The library works in heights above mean sea level. A request with an ellipsoidal height is refused with an explanation; the application converts it first. A geoid model that does this inside the library can be added later without changing existing types.
- **The conversion uses a height above mean sea level as if it were ellipsoidal,** for the radar and the ground alike. Both shift by the same amount, so the picture stays consistent. At a distance of 100 km this changes lengths by 0.8 m where the two surfaces are 48 m apart, as around the test place, and by 1.7 m at the greatest separation on Earth, about 106 m. If the separation differs between radar and area, the radar's height is wrong by that difference, usually a few metres.
- "Mean sea level" is not one surface: DGM1 uses DHHN2016, GLO-30 uses EGM2008. Every elevation grid and every scene carries its exact datum, and data with different datums are never combined without an explicit conversion (see [30-data-sources.md](30-data-sources.md)).
- A radar height above mean sea level is read in the datum of the scene. `ProductInfo` names that datum. So the same number means a slightly different height over another terrain source; next to flight altitudes the difference is small.

## Request inputs: one place for the convention

**Decided** (see the [requirements](../../../../docs/02-requirements.md)):

| Input | Meaning |
| --- | --- |
| Centre point | Geographic point that becomes the centre of a SAR image |
| Slant range | Distance from the radar to the centre of the swath |
| Swath width | Extent of the area on the ground, across the flight path |
| Centre direction | Direction from the radar to the centre of the sector |
| Direction reference | True north or aircraft nose. No default |
| Sector angle | Opening of the whole sector |
| Sector beam width | Width of the single radar beam |

Exactly one class interprets these inputs: `RequestConvention` in `Core`. The product modules never see them. They take a resolved `Scan` or `SarArea`, so a changed meaning is changed in one place.

```csharp
public enum DirectionReference { TrueNorth = 1, AircraftNose = 2 }   // 0 is refused

public sealed record ScanInputs {                            // MTI, weather, PPI
    public double? CentreDirectionDegrees { get; init; }
    public DirectionReference? DirectionReference { get; init; }
    public double? SectorAngleDegrees { get; init; }
    public double? SectorBeamWidthDegrees { get; init; }
    public double? CentreElevationDegrees { get; init; }
    public double? ElevationOpeningDegrees { get; init; }
    public double? MinimumRangeMetres { get; init; }         // slant range
    public double? MaximumRangeMetres { get; init; }         // slant range
}

public sealed record SarInputs {
    public GeoQuad? Polygon { get; init; }                   // or a point, or a slant range
    public GeoPoint? CentrePoint { get; init; }              // image centre
    public double? OrientationDegrees { get; init; }         // see page 53
    public double? SlantRangeMetres { get; init; }
    public double? SwathWidthMetres { get; init; }
    public double? CentreDirectionDegrees { get; init; }
    public DirectionReference? DirectionReference { get; init; }
    public double? AlongTrackLengthMetres { get; init; }
}

public sealed class RequestConvention {
    public static RequestConvention Default { get; }
    public Resolved<Scan>    ToScan(ScanInputs inputs, ScanDefaults defaults, PlatformState radar);
    public Resolved<SarArea> ToSarArea(SarInputs inputs, PlatformState radar, double groundHeightMetres);
    public Resolved<SarArea> ToSarArea(SarInputs inputs, SarSeries series);   // radar and reference height from the series
}
```

The inputs are nullable so that a missing value is noticed. A plain number would silently be 0.

### Missing or impossible inputs

"Refused" means `InvalidRequestException` with the name of the field and what is expected.

| Input | Missing | Impossible |
| --- | --- | --- |
| Centre direction | Refused, also for a full circle, where it sets the first spoke. Not needed for a SAR point or polygon | Any finite number is accepted and brought into 0 to 360 |
| Direction reference | **Refused** wherever a direction is given or needed. Message: state true north or aircraft nose | Aircraft nose without a known heading: refused |
| Sector angle | Refused | Not above 0, or above 360: refused |
| Sector beam width | Refused | Not above 0, or above 360: refused. Wider than the sector: one beam, with a notice |
| Slant range (SAR) | Refused, unless a point or a polygon is given. With a point, the point wins and the difference is reported | Checked only if it places the area. Shorter than the height above ground, or near edge at or behind the point below the aircraft: refused |
| Orientation (SAR) | The radar's own grid | Any finite number is accepted. Valid with all three ways of placing. Together with slant-range output: refused |
| Swath width (SAR) | Refused, unless a polygon is given | Not above 0: refused |
| Length along the path (SAR) | **Decided:** equals the swath width | Not above 0: refused |
| Nearest range | 0 | Not below the farthest: refused |
| Farthest range | Reaches to the edge of the aircraft's region (see [40-simulation.md](40-simulation.md)); refused if there is no region | Beyond the region: cut, with a notice |
| Elevation centre and opening | From `ScanDefaults` of the product, with the notice `input.defaulted` | The **lower or upper edge** of the sector outside −90 to 90: refused. The opening itself may be up to 180 |

The inputs say nothing about elevation, so each product brings its own `ScanDefaults` as `WeatherRadar.Defaults`, `MtiRadar.Defaults` and `PpiRadar.Defaults`. The caller names them in `ToScan`:

| Product | Elevation centre | Elevation opening | Reason |
| --- | --- | --- | --- |
| Weather | 0 degrees | The beam width: one row | A level cut at the aircraft's height. For a volume, the caller gives an opening |
| MTI | 0 degrees | 180 degrees | No target is left out because of its height |
| PPI | −40 degrees | 100 degrees | From straight down to 10 degrees above the horizontal: one tall beam |

- `Resolved<T>` carries the result and a list of notices. `SarInputs` and `ScanInputs` are separate, so an input that a product does not use cannot be given.
- For SAR the centre direction points to the centre of the area. It counts at the radar, from north there; the look direction of the result counts at the area (page 53).
- A SAR area comes from a point, a slant range or a polygon. Placement, orientation and what makes neighbouring images match are on [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md).
- The four-point polygon needs none of these inputs; an orientation may be added. `GeoQuad` accepts any four-sided polygon that does not cross itself and refuses others with the reason.
- `PlatformState` holds time, position, velocity and heading. If it comes from an `IPlatformSource`, it also holds the aircraft's identity and region. Velocity and heading may be unknown (null). An unknown heading is never replaced by the course over ground.
- **Velocity and acceleration are given in east, north and up at the object's own position**, for aircraft and targets alike. Code that uses them in another frame converts them through `LocalFrame`. Copied without conversion between frames 100 km apart, 30 m/s across the line of sight would show as about 0.5 m/s along it.
- `SarArea` carries what `SarPlacement` on page 53 reports, except the shift of the centre, which needs the pixel spacing. It also holds the given polygon, the given orientation (null means the radar's own grid) and its `SarSeries`. `ToSarArea` knows no terrain, so the series' `TerrainOrigin` is still null. `SarArea.WithScene(SceneSettings)` returns a copy with it and changes nothing else; `ResolveAsync` uses that.

## Sector, spokes, areas

```csharp
public readonly record struct Sector(
    double CentreAzimuthDegrees, double AzimuthOpeningDegrees,      // opening 0..360
    double CentreElevationDegrees, double ElevationOpeningDegrees,
    double MinimumRangeMetres, double MaximumRangeMetres);

public sealed class Scan {
    public static Scan Create(Sector sector, double beamWidthDegrees);   // checks every value
    public Sector Sector { get; }
    public double BeamWidthDegrees { get; }
}

public sealed record Spoke {
    public required double AzimuthDegrees { get; init; }            // centre
    public required double ElevationDegrees { get; init; }          // centre
    public required double AzimuthOpeningDegrees { get; init; }     // width of the beam
    public required double ElevationOpeningDegrees { get; init; }
    public required double StartRangeMetres { get; init; }          // near edge of block 0
    public required double BlockLengthMetres { get; init; }
    public required ReadOnlyMemory<ushort> Blocks { get; init; }    // 0..1023
    public ReadOnlyMemory<BlockState>? States { get; init; }        // null: every block is valid
}

public enum BlockState : byte { Valid, NotObserved, OutsideCoverage }

public enum SpokeQuantity { PrecipitationIntensity = 1, EchoIntensity = 2 }
```

- A sector is a centre and an opening, not a start and an end. That avoids the question of which way round a sector across north runs.
- **Three angles that are easy to mix up:** the sector angle is the whole opening, the beam width is the opening of one spoke, and the spacing is the step from one spoke's centre to the next. `SpokeSet` states all three. Spacing and beam width differ when the sector is not a whole number of beams.
- **The value 0 means "measured, nothing there".** A block without a measurement has a different `BlockState`, and its value is 0 but must not be read.
- Weather and PPI return the same `Spoke`. The surrounding `SpokeSet` names the quantity, so a consumer cannot mistake one for the other.
- Block *i* covers the slant ranges from `StartRange + i * BlockLength` to `StartRange + (i + 1) * BlockLength`.

## The scene: features, not triangles

`Ppi` and `Sar` need the same content in different shapes: `Sar` needs triangles at centimetre precision over a few kilometres, `Ppi` needs heights and surface types over tens of kilometres. So they share a description of the content, and each converts it.

```csharp
public sealed class Scene {
    public static Scene Create(SceneParts parts);          // checks, copies, or throws
    public LocalFrame Frame { get; }
    public TerrainGrid Terrain { get; }                    // GroundGrid or SurfaceGrid, see page 30
    public ImmutableArray<Solid> Solids { get; }           // footprint, base, underside, top, roof
    public ImmutableArray<BridgeDeck> Bridges { get; }     // cross-sections with height, thickness
    public ImmutableArray<SurfacePatch> Surfaces { get; }  // roads, water, land cover
    public ImmutableArray<Prop> Props { get; }             // trees, cars, wind turbines, windmills
    public CreditSet Credits { get; }
    public SceneReport Report { get; }
}

public sealed record SceneReport {
    public required TerrainOrigin Terrain { get; init; }
    public required HeightShares BuildingHeights { get; init; }     // counts by origin, see page 30
    public required double FilledMarginShare { get; init; }
    public required ImmutableArray<SeedUse> Seeds { get; init; }    // for example of the props
    public required ImmutableArray<Notice> Notices { get; init; }
}

public sealed record TerrainOrigin(string SourceId, string DatasetVersion, string? Method);  // "ground/2", or null

public sealed record TerrainResult(
    LocalFrame Frame, TerrainGrid Terrain, TerrainOrigin Origin,    // Frame: the one the grid is in
    CreditSet Credits, ImmutableArray<Notice> Notices);

public sealed class SceneRequest {
    public required LocalFrame Frame { get; init; }                 // of the scene and its terrain grid
    public required SceneFootprint RequestedArea { get; init; }     // must be covered by the source
    public required GeoBounds LoadedArea { get; init; }             // with margins; contains the requested area
    public required double SmallestDetailMetres { get; init; }      // also the finest useful terrain spacing
    public required DateTimeOffset Time { get; init; }
    public SurfaceModelPolicy? SurfacePolicy { get; init; }
    public SceneObjects Objects { get; init; }                     // Single (default) or AsAreas
    public string? RequiredElevationSource { get; init; }           // chosen by the application
    public TerrainOrigin? RequiredTerrain { get; init; }            // fixed by an earlier answer
}

public sealed class SceneFootprint {                                // exact outline, not only its bounds
    public static SceneFootprint FromQuad(GeoQuad quad);
    public static SceneFootprint FromSector(GeoPoint radar, Sector sector, double groundRadiusMetres);
    public bool Contains(GeoPoint point);
}

public interface ISceneSource {
    ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct);
    ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct);
    ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct);
}

// Metres above mean sea level, for the whole LoadedArea
public sealed record HeightExtent(double LowestGroundMetres, double HighestGroundMetres, double HighestTopMetres);
```

**Heights before loading.** `GetHeightExtentAsync` gives bounds for everything that the other two methods would return for the same request, whichever elevation source they would use. The bounds may be too wide, never too narrow. So a source can answer from the extremes of its tiles and the greatest height of any object, without building the scene.

- **Filled places count too:** ground filled from up to 1 km away, and water levels read from a shore outside the area.
- **The highest top** is never below the highest ground. It includes buildings, bridges and props.
- **Highest ground and highest top are separate** because the slant-range search looks for ground only. A mast would widen its search, possibly to places without data.
- `FixedSceneSource` calculates the bounds from its whole scene.

**Requested and loaded area are two things.** Whether a source covers the scene is decided on `RequestedArea` alone; gaps in the rest are filled or left open (see [35-height-and-terrain-rules.md](35-height-and-terrain-rules.md)). For a SAR image the requested area is its rectangle **plus the border that finished pixels need**: the reach of the resolution filter, and 2 pixels more if the image is turned. Margins for shadows, layover, reflections and vehicles belong to the loaded area only.

**The request names the frame.** `Scene.Frame` and the grid of a `TerrainResult` use exactly this frame, and the corners of the grid lie at whole multiples of the spacing from its origin. If the source chose the frame, two images of a series would get differently placed grids. `Sar` passes the frame at the series' anchor, `Ppi` the one at the point below the radar, both with their origin at height 0 above mean sea level. While `ResolveAsync` still looks for the ground height, there is no anchor yet; it uses a frame at the expected centre, and the series keeps the results as numbers.

**A hand-built scene keeps its own frame.** `FixedSceneSource` answers in the frame of its scene, whatever the request names. So the answer always says which frame it is in, and the products check it: `ResolveAsync` reads the ground height through `TerrainResult.Frame`, and `RenderAsync` refuses a scene whose frame differs from the requested one. Without that check, terrain and buildings would silently end up in the wrong place.

**The same terrain from resolving to rendering.** `ResolveAsync` puts the `TerrainOrigin` of its answer into the `SarArea`, and its credits and notices into the `Resolved` result. `RenderAsync` passes it back as `RequiredTerrain`. If that source or version is no longer available, the request fails with `DataUnavailableException`; it never changes to another source silently.

**From the scene into the product.** The scene source takes `Seeds`, credits and notices of the `IPropSource` into `Report` and `Credits`. `Sar` and `Ppi` copy the report's seeds, notices and height shares into their `ProductInfo`.

### The parts of a scene

```csharp
public readonly record struct FeatureId(string Value);                       // "osm:way/123"
public readonly record struct PlanePoint(float EastMetres, float NorthMetres);

public sealed record Solid {                                                 // a building or a part of one
    public FeatureId? Id { get; init; }
    public required ImmutableArray<PlanePoint> Outline { get; init; }
    public ImmutableArray<ImmutableArray<PlanePoint>> Holes { get; init; } = [];
    public required float BaseUpMetres { get; init; }                        // lowest ground under the building
    public Sourced<float>? UndersideUpMetres { get; init; }                  // raised parts only; null: walls start at the base
    public required Sourced<float> TopUpMetres { get; init; }                // roof included
    public required Sourced<RoofShape> Roof { get; init; }
    public required Sourced<float> RoofHeightMetres { get; init; }           // part of the height that is roof
    public double? RoofDirectionDegrees { get; init; }                       // see page 35; null: by rule
}

public readonly record struct DeckSection(PlanePoint Left, PlanePoint Right, float UpMetres);

public sealed record BridgeDeck {
    public FeatureId? Id { get; init; }
    public required Sourced<ImmutableArray<DeckSection>> Sections { get; init; }   // at least 2, along the course
    public required Sourced<float> ThicknessMetres { get; init; }
    public required SurfaceClass Class { get; init; }                        // of the top; sides and underside are concrete
}

public sealed record SurfacePatch {
    public FeatureId? Id { get; init; }
    public required SurfaceClass Class { get; init; }
    public required ImmutableArray<PlanePoint> Outline { get; init; }
    public ImmutableArray<ImmutableArray<PlanePoint>> Holes { get; init; } = [];
    public required ValueOrigin OutlineOrigin { get; init; }                 // Estimated if a width was assumed
    public float? MeanObjectHeightMetres { get; init; }                      // exactly for BuiltUp on ground
}

public sealed record Prop {
    public required PropKind Kind { get; init; }
    public required GeoPoint Position { get; init; }
    public required double LengthMetres { get; init; }                       // along the orientation
    public required double WidthMetres { get; init; }
    public required double HeightMetres { get; init; }
    public required ValueOrigin SizeOrigin { get; init; }                    // Estimated if any of the three is
    public required double OrientationDegrees { get; init; }
    public double? BaseHeightMetres { get; init; }                           // above mean sea level; set by the scene source
}
```

- **`UpMetres` is the height in the scene's frame, not above sea level.** That holds for the terrain grid, solids and bridge decks. 5 km from the origin the two differ by 2 m, at 50 km by 196 m. The scene source converts once, while it resamples; the ray tracer then uses the numbers as they are, and a flat hand-built scene stays exactly flat. Sizes such as a roof height or a thickness are plain lengths. A prop has a geographic position, so its base height is above mean sea level.
- **Outlines:** the first point is not repeated at the end. Seen from above, outer outlines run counter-clockwise and holes clockwise. That holds for solids and surfaces; `Scene.Create` refuses anything else. It does not check whether an outline crosses itself: the scene source repairs or drops such an outline, and the triangulation in `Sar` refuses it, naming the object.
- **Identity decides the order.** A scene source lists solids, bridges and, within one step of the order on page 35, surfaces by `FeatureId` (ordinal comparison), and props by kind, latitude and longitude. So the order does not depend on the loaded area. `Scene.Create` keeps the order it is given. In a hand-built scene the identity may be missing.
- **A deck is a row of cross-sections.** Between two sections lie two triangles, split from the left point of the first to the right point of the second. A list of heights around an outline would leave open where the deck bends. The width follows the sections; a wider part gets its own.
- `Scene.Create` also refuses: an underside below the base; a top that is not above underside or base; a roof height below 0 or greater than the body; a flat roof with a height; a thickness, or a size of a prop, that is not above 0; a prop without a base height; a mean object height that is missing for `BuiltUp`, present for another class, or placed on a `SurfaceGrid`, where it would count twice; enum values that are not defined.
- **Enums start at 1** and 0 is refused, unless 0 has a safe meaning: `SurfaceClass.UnknownGround`, `BlockState.Valid` and `LicenceDuties.None`.

### Checked once, then unchangeable

`Scene`, `Scan` and `SarArea` are **classes without a public constructor**. The only way to get one is a `Create` method that checks everything, or `RequestConvention` for the last two. A public record would not do: `with` could put a surface model under existing buildings, and a list handed in could be changed afterwards from outside.

- `SceneParts` is the open, changeable form for building by hand. `Scene.Create` copies its lists into immutable arrays, **at every level**: outlines, holes, deck sections and the lists in the report as well. `Solid`, `BridgeDeck`, `SurfacePatch`, `Prop` and `SceneReport` hold only immutable values. It refuses buildings on a `SurfaceGrid`, a missing `CreditSet`, and values that are not finite.
- `GroundGrid.Create` and `SurfaceGrid.Create` take origin and spacing in the local frame, the exact datum, and heights (`UpMetres`, see above) at the cell corners, row by row from south to north. `NaN` means no data and is the only value allowed that is not finite.
- A grid copies the array it is given. The library's own readers fill a builder that hands its memory over without a copy and cannot be used afterwards.
- `Scan.Create` checks the sector as well, including its elevation edges. `Sector` alone is a plain value without a promise.
- `SarSeries` stays a record, because applications store it. It is checked each time it is used.

**Roads, water and land cover** change no heights, except for the level of standing water. They give the terrain a surface class; where they overlap, a fixed order decides. **Bridge decks** are bodies above the terrain with their own height and clearance, and their origin is recorded as for buildings. Both rules are in [35-height-and-terrain-rules.md](35-height-and-terrain-rules.md).

The policy for surface models is explained in [30-data-sources.md](30-data-sources.md). **How objects arrive** is an explicit setting of the request, `Objects`:

- `Single`, the default: each building, road, tree and car by itself.
- `AsAreas`: no roads, tracks, railways, bridges, trees or cars, and mapped built-up areas as a `SurfacePatch` with one assumed height instead of buildings (see [35-height-and-terrain-rules.md](35-height-and-terrain-rules.md)). Water, land cover and wind machines stay. A notice, `scene.objects-as-areas`, says what is missing. Without this, a PPI picture with a radius of 50 km would have to load every building in 7,850 square kilometres.

Rejected: choosing it from `SmallestDetailMetres` (changed on 2026-12-23). A SAR image with pixels of 30 m would lose its roads and buildings, and one with 29 m would not. `SmallestDetailMetres` sets the spacing of the terrain and nothing else.

With a surface model used as it is, no building is asked of the map, in either setting: the model holds them already.

`SurfaceClass` names the material (asphalt, concrete, roof, metal, vegetation, tree, soil, water and so on). `Vegetation` is grass and other low growth, also the ground of a wood whose trees stand in the scene as props. `Tree` is for the trees themselves, and for a wood whose trees are not in the scene one by one. It holds no radar values. Those belong to `Sar` and `Ppi`, in replaceable tables.

## Targets

`Mti` and `Sar` get moving things through the same interface:

```csharp
public enum TargetType { Air = 1, Ground = 2, Maritime = 3 }          // 0 is refused

public sealed record SourceResult<T>(
    ImmutableArray<T> Items, CreditSet Credits, ImmutableArray<Notice> Notices);

public interface ITargetSource {
    IReadOnlyList<SeedUse> Seeds { get; }
    ValueTask<SourceResult<Target>> GetTargetsAsync(TargetQuery query, CancellationToken ct);
}

public interface IPropSource {
    IReadOnlyList<SeedUse> Seeds { get; }
    ValueTask<SourceResult<Prop>> GetPropsAsync(GeoBounds area, CancellationToken ct);
}

public interface IPlatformSource {
    PlatformState GetState(string platformId, DateTimeOffset time);   // unknown aircraft: InvalidRequestException
}

public sealed record TargetQuery(
    GeoBounds Area, TargetType Type, IReadOnlyList<DateTimeOffset> Times, PlatformState? Radar);

public sealed record Target(
    ulong Id, TargetType Type, TargetSize Size, IReadOnlyList<TargetState> States);  // one per time
```

- **Credits and notices travel with the answer.** Vehicles on OSM roads bring the OSM credit, and a missing map brings `roads.unavailable`, also with an empty list. The product takes both over. `CompositeTargetSource` unites them.
- Props come without a height above sea level; the scene source stands them on its terrain and unites their credits with its own.

A `TargetState` holds position, velocity, acceleration and heading. MTI asks for one time. SAR asks for several across the exposure (see [57-sar-moving-vehicles.md](57-sar-moving-vehicles.md)). A target counts as inside the area if it is there at any of the times.

## What every result carries

```csharp
public interface IRadarProduct { ProductInfo Info { get; } }

public sealed record ProductInfo {
    public required DateTimeOffset Time { get; init; }        // simulated time of the product
    public required IReadOnlyList<SeedUse> Seeds { get; init; }   // purpose and value, see page 40
    public required string LibraryVersion { get; init; }
    public required PlatformState? Radar { get; init; }
    public string? VerticalDatum { get; init; }               // of the terrain used, if any
    public HeightShares? BuildingHeights { get; init; }       // counts by origin, see page 30
    public required CreditSet Credits { get; init; }          // see page 30
    public required IReadOnlyList<string> Profiles { get; init; } // rules and tables with version, e.g. "height/1"
    public required IReadOnlyList<Notice> Notices { get; init; }
}
```

- Products contain no map identities, road names or road geometry, also not in notices. The reason is in [30-data-sources.md](30-data-sources.md), "Keeping licences apart".
- `Credits` is required and has no default. A product made only from synthetic input says so with `CreditSet.None`.
- A `Notice` has a stable code and a text, for example `heights.estimated` with the counts, `ground.estimated-from-surface`, `roads.unavailable` or `input.defaulted`. Notices report limits of a valid result; a failure is an exception (see [70-backend-use.md](70-backend-use.md)).
- **`GeoQuad` in JSON is its four corners.** Reading goes through the constructor, so a bad quadrangle is refused there too, and a backend can take `SarInputs` straight from a web request.
- **64-bit numbers are text in JSON:** target and track numbers and seeds. JavaScript holds whole numbers exactly only up to 2^53 and would silently change larger ones. The types carry the attribute for `System.Text.Json`, so any setting of that serialiser gives the same result. Other serialisers ignore the attribute, and nothing is promised for them.
- Time, seeds, profiles, library version, request and the data versions in the credits are together what is needed to make the product again.
