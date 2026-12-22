# Shared types, frames and request conventions

classification: [ATTN-PUBLIC]

- **Scope:** Which types, coordinate frames, units and request conventions do all modules share?
- **Keywords:** Core, WGS84, ENU, vertical datum, units, sector, polygon, spoke, request inputs, slant range, swath width, credits, provenance
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [requirements](../../../../docs/02-requirements.md); [plan, step 2](../20-radar-products-plan.md); arithmetic on this page

Proposed.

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
- **Precision:** a `float` resolves about 1 mm at 16 km from the origin. Scene coordinates stay inside that. The radar can be 100 km away, so its position and all ranges are `double`.
- **Hand-built scenes** may be given directly in a local frame. Known-answer tests then have exact flat geometry with no geodesy in between.
- Areas that touch latitudes beyond 85 degrees are refused. Areas across the 180 degree meridian work, because computing happens in local frames.

### Heights

A height without its reference is a bug waiting to happen: heights above the ellipsoid and above sea level differ by tens of metres in many places.

```csharp
public enum VerticalReference { Ellipsoid, MeanSeaLevel }
public readonly record struct GeoPosition(
    double LatitudeDegrees, double LongitudeDegrees,
    double HeightMetres, VerticalReference Reference);
```

- The library works in heights above mean sea level. An ellipsoidal height is accepted only if an `IGeoidModel` is configured; otherwise the request is refused with an explanation.
- "Mean sea level" is not one surface: DGM1 uses DHHN2016, GLO-30 uses EGM2008. Every elevation grid and every scene carries its exact datum, and data with different datums are never combined without an explicit conversion (see [30-data-sources.md](30-data-sources.md)).
- A radar height above mean sea level is read in the datum of the scene. `ProductInfo` names that datum.

## Request inputs: one place for the convention

The application supplies slant range, swath width, sector angle and scan sector beam width. How each product reads them is a working reading that may change. So exactly one class interprets them: `RequestConvention` in `Core`. The product modules never see the four raw values. They take a resolved `Sector` or `SarArea`.

```csharp
public sealed record RadarInputs {
    public double? SlantRangeMetres { get; init; }
    public double? SwathWidthMetres { get; init; }
    public double? SectorAngleDegrees { get; init; }
    public double? ScanSectorBeamWidthDegrees { get; init; }
    public double? AlongTrackLengthMetres { get; init; }  // SAR only
    public double? MinimumRangeMetres { get; init; }
    public double? MaximumRangeMetres { get; init; }
    public AngleReference SectorAngleReference { get; init; } = AngleReference.TrueNorth;
}

public sealed class RequestConvention {
    public static RequestConvention Default { get; }
    public Resolved<Sector>  ToSector(RadarInputs inputs, PlatformState radar);
    public Resolved<SarArea> ToSarArea(RadarInputs inputs, PlatformState radar);
    public SarArea           FromPolygon(GeoQuad polygon, PlatformState radar);
}
```

| Input | SAR | MTI, weather, PPI |
| --- | --- | --- |
| Slant range | Distance from the radar to the centre of the swath | not used |
| Swath width | Extent of the area on the ground, across the flight path | not used |
| Sector angle | Direction from the radar to the area's centre | Direction of the sector's centre |
| Scan sector beam width | not used | Angular opening of the sector |
| Range limits | not used | Nearest and farthest range; default: up to the edge of the aircraft's region |

`Resolved<T>` carries the result and a list of notices. An input that a product does not use produces a notice, so nothing is ignored silently.

**Gaps in the four inputs, for SAR:**

- They give no extent along the flight path. Proposed: `AlongTrackLengthMetres`, which defaults to the swath width and so gives a square area.
- They do not say whether an angle counts from true north or from the aircraft's nose. Proposed: `SectorAngleReference`, default true north.

The four-point polygon remains the direct way and needs none of these. `GeoQuad` accepts any four-sided polygon that does not cross itself and refuses others with the reason.

## Sector, spokes, areas

```csharp
public readonly record struct Sector(
    double CentreAzimuthDegrees, double AzimuthOpeningDegrees,      // opening 0..360
    double CentreElevationDegrees, double ElevationOpeningDegrees,
    double MinimumRangeMetres, double MaximumRangeMetres);

public sealed record Spoke {
    public required double AzimuthDegrees { get; init; }            // centre
    public required double ElevationDegrees { get; init; }          // centre
    public required double AzimuthOpeningDegrees { get; init; }
    public required double ElevationOpeningDegrees { get; init; }
    public required double StartRangeMetres { get; init; }
    public required double BlockLengthMetres { get; init; }
    public required ReadOnlyMemory<ushort> Blocks { get; init; }    // 0..1023
}

public enum SpokeQuantity { PrecipitationIntensity, EchoIntensity }
```

- A sector is a centre and an opening, not a start and an end. That avoids the question of which way round a sector across north runs.
- Weather and PPI return the same `Spoke`. The surrounding `SpokeSet` names the quantity, so a consumer cannot mistake one for the other.
- Block *i* covers the ranges from `StartRange + i * BlockLength` to `StartRange + (i + 1) * BlockLength`.

## The scene: features, not triangles

`Ppi` and `Sar` need the same content in different shapes: `Sar` needs triangles at centimetre precision over a few kilometres, `Ppi` needs heights and surface types over tens of kilometres. So they share a description of the content, and each converts it.

```csharp
public sealed record Scene {
    public required LocalFrame Frame { get; init; }
    public required TerrainGrid Terrain { get; init; }             // GroundGrid or SurfaceGrid, see page 30
    public required IReadOnlyList<Solid> Solids { get; init; }     // footprint, base, top, roof
    public required IReadOnlyList<SurfacePatch> Surfaces { get; init; }  // roads, water, land cover
    public required IReadOnlyList<Prop> Props { get; init; }       // trees, cars, wind turbines
    public required CreditSet Credits { get; init; }
    public required SceneReport Report { get; init; }              // heights by origin, gaps
}

public interface ISceneSource {
    ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct);
}
```

`SceneRequest` holds the area, the smallest detail that matters and the time. A source may merge objects below that size into a built-up `SurfacePatch` with a mean height; without this, a PPI picture with a radius of 50 km would have to load every building in 7,850 square kilometres.

`SurfaceClass` names the material (asphalt, concrete, roof, metal, vegetation, soil, water and so on). It holds no radar values. Those belong to `Sar` and `Ppi`, in replaceable tables.

## What every result carries

```csharp
public interface IRadarProduct { ProductInfo Info { get; } }

public sealed record ProductInfo {
    public required DateTimeOffset Time { get; init; }        // simulated time of the product
    public required ulong Seed { get; init; }
    public required string LibraryVersion { get; init; }
    public required PlatformState? Radar { get; init; }
    public string? VerticalDatum { get; init; }               // of the terrain used, if any
    public HeightShares? BuildingHeights { get; init; }       // counts by origin, see page 30
    public required CreditSet Credits { get; init; }          // see page 30
    public required IReadOnlyList<Notice> Notices { get; init; }
}
```

- Products contain no map identities, road names or road geometry, also not in notices. The reason is in [30-data-sources.md](30-data-sources.md), "Keeping licences apart".
- `Credits` is required and has no default. A product made only from synthetic input says so with `CreditSet.None`.
- A `Notice` has a stable code and a text, for example `heights.estimated` with the counts, `ground.estimated-from-surface`, `roads.unavailable` or `input.unused`. Notices report limits of a valid result; a failure is an exception (see [70-backend-use.md](70-backend-use.md)).
- Time, seed, library version, request and the data versions in the credits are together what is needed to make the product again.

## Left for part B

- Whether the working reading of the four inputs matches how real radars define them (geometry and formats notes).
- The image grid's orientation and whether slant range, ground range or both are offered (geometry note).
- The final fields of plots and tracks (formats note); first shape in [60-weather-mti-ppi.md](60-weather-mti-ppi.md).
