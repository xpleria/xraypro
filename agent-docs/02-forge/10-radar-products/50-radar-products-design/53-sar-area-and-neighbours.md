# SAR area, orientation and neighbouring images

classification: [ATTN-PUBLIC]

- **Scope:** How is a SAR area placed and turned on the ground, and what makes neighbouring images match?
- **Keywords:** geo point, image centre, corners, orientation, look direction, neighbouring images, seam, series, fixed geometry, scene content, speckle at the edge
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [requirements, "SAR images"](../../../../docs/02-requirements.md); [50-sar-pipeline.md](50-sar-pipeline.md); [55-sar-image-formation.md](55-sar-image-formation.md); arithmetic on this page

**Decided:** the three ways to give an area, the square default, the returned corners and orientation, the optional orientation in the request, and that neighbouring images show the same things. How this is done is proposed here.

## Placing the area

| Way | Needs | Look direction |
| --- | --- | --- |
| Point | Image centre, swath width | From the aircraft to the point |
| Slant range | Slant range, swath width, centre direction with its reference | The centre direction |
| Polygon | Four corners | From the aircraft to the polygon's centre |

With a point, the aircraft's position already fixes range and direction. If the caller gives a slant range or a direction as well, **the point wins**, and the result reports the given value, the calculated value and the difference. Refusing contradictory values was considered: it would reject requests because the aircraft has moved a little since the caller calculated the range.

## Orientation

**The look direction and the orientation are two things.** The look direction follows from aircraft and area; it sets shadows and layover, and no request can turn it by wishing. The orientation only says how the picture's rectangle lies on the ground.

- `OrientationDegrees` is the direction on the ground of the picture's upper edge side ("up"), clockwise from true north. "Right" is 90 degrees further clockwise. So the picture is always a turned map, never a mirrored one.
- **The length along the path is the side in the direction "up", the swath width the side to the right.** For images along a road, the orientation is the bearing of the road segment.
- **Default:** look direction minus 90 degrees. Then "up" lies along the flight path and columns run from near to far. This is the radar's own grid.
- Orientation 0 gives a picture with north at the top.
- It always counts from true north, because it describes the ground and not the aircraft.

### How a turned image is made

1. Calculate energy in the radar's grid, as always, but only on the section of each line that the turned rectangle covers, plus the margins.
2. Transfer the sums to the picture's grid by bilinear interpolation.
3. Apply noise, resolution and speckle in the picture's grid. The resolution cell is equally large in both directions, so it does not matter that the grid is turned.

**Cost:**

| | Radar's own grid | Turned by 45 degrees |
| --- | --- | --- |
| Rays | 1 | about 1, plus the margins; only the covered section of each line is traced |
| Image lines | 1 | up to 1.41 times as many, each shorter on average |
| Memory | Blocks in progress | The whole image as 32-bit values, 400 MB for 5 x 5 km at 0.5 m, because a finished row needs nearly all lines |
| Sharpness | - | Slightly softer before the resolution filter, which is wider than the interpolation |

`Estimate` includes this. Slant-range output exists only in the radar's own grid; an orientation is refused there.

Adding up directly in the turned grid was rejected: lines and pixels then cross at an angle and leave a visible pattern of brighter and darker pixels.

## What the result reports

```csharp
public sealed record SarPlacement {
    public required GeoQuad Corners { get; init; }              // outer edges of the corner pixels
    public required GeoPoint Centre { get; init; }
    public required double OrientationDegrees { get; init; }
    public required double LookDirectionDegrees { get; init; }
    public required double SlantRangeMetres { get; init; }      // calculated, to the centre
    public double? RequestedSlantRangeMetres { get; init; }
    public double? SlantRangeDifferenceMetres { get; init; }    // requested minus calculated
    public double? DirectionDifferenceDegrees { get; init; }
    public required SarSeries Series { get; init; }             // see below
}
```

- The corners are those of the finished picture, not of the request. The size is rounded up to whole pixels, and the centre moves by at most half a pixel in each direction to fit the grid.
- They lie on the reference height of page 55. On sloping ground a point at the picture's edge can differ from them, as page 55 explains.

## What "match" means

### The content always matches

Two images show the same buildings with the same heights and roofs, the same bridges, trees and parked cars, in any order of requests and without any setting. The rule behind it:

> Everything in a scene depends on the object itself or on a fixed grid on the Earth, never on the requested area.

| What could break it | Rule |
| --- | --- |
| Trees and cars generated from a clipped area | They are generated per fixed cell of 100 m on the Earth, from the world seed, the cell and the `FeatureId` of the complete area, and kept if they lie inside that area. The request then only selects |
| Objects cut at the scene's edge | Never cut. An object that touches the enlarged scene is loaded whole |
| Different level of detail | `Sar` always asks for single objects and never for merged built-up areas |
| Height of a building's base | From the source's own cells under the whole footprint, not from the scene's resampled grid |
| Water level | From the whole water body's shore, as far as the source has data, not from the visible part. Calculated once per water body and source |
| Bridges | From both ends of the whole bridge, also outside the scene |
| Ground estimated from a surface model | In fixed tiles of the source's own grid, each with a margin as wide as the farthest search |
| Parked cars depending on time | They do not. Time affects targets and weather only |
| Data refreshed between two requests | Only by an explicit refresh; every result names its data versions |

**One thing can differ without a setting: the terrain source.** It is chosen per scene, so one square may lie on the 1 m ground model and the next on the 30 m model. The choice does not depend on the order of requests, and the notice `terrain.fallback` reports it. A series prevents it (below), as does naming the required source.

### The picture matches only for the same geometry

Shadows and layover depend on where the radar is. They differ at the shared edge

- when the aircraft has moved between the two requests, and
- **also from one fixed position**, because each centre has its own look direction. Example: two squares of 1 km side by side, 10 km away, are seen in directions 5.7 degrees apart. The shadow of the 20 m box from [80-testing.md](80-testing.md) ends 6.7 m further to the side.

Both images are right, just as two real images would be. An application that wants no seam has to fix the geometry.

## A series: images without seams

```csharp
public sealed record SarSeries {
    public required SarGeometry Geometry { get; init; }
    public required SceneSettings Scene { get; init; }   // terrain source, policy, rule and data versions
}

public sealed record SarGeometry(
    GeoPosition PathPoint, double PathDirectionDegrees, bool LooksRight,
    GeoPoint Anchor, double ReferenceHeightMetres, SarExposure Exposure);
```

Every result contains its `SarSeries`. **The application passes it to the next request**, and that image is made from the same virtual path. Nothing else is needed:

```csharp
var first = await imager.RenderAsync(await Request(points[0], series: null));
foreach (var point in points.Skip(1))
    images.Add(await imager.RenderAsync(await Request(point, first.Placement.Series)));
```

**Why this has no seams:** the virtual path is a straight line. Along it, each image line has its own radar position at a right angle. A point on the ground is therefore seen from the same place, whichever image it falls into. This works in every direction: along the path the lines continue, and across it only the distance grows.

What the series fixes:

| Fixed | Effect at the edge |
| --- | --- |
| Path, look direction, altitude | Same shadows and layover |
| Reference height and anchor | Same position for the same point, same terrain grid |
| Pixel grid, counted from the anchor | Pixels of two images coincide if spacing and orientation are equal. If the centres are a whole number of pixels apart, squares touch exactly |
| Lines and ray angles, counted from the path | The same rays hit the same places |
| Numbering of objects by identity | Ties between surfaces are decided the same way |
| Exposure: time, duration, path speed | Moving vehicles and their echoes agree as well |
| Terrain source, policy, versions | No change of source. If the source does not cover the next area, or the data were refreshed, the request is refused |

**Speckle continues across the edge.** In a series its random numbers count from the anchor's pixel grid and use the series' geometry instead of the request's own. The filter reads a few pixels beyond the edge, so it sees the same surroundings from both sides. Without a series, speckle in two images is independent, as between two real images; its strength is the same, but the grain does not continue.

**Promise:** where two images of a series with the same pixel spacing, resolution, looks, orientation and measurement seed overlap, their values are equal except for rounding (relative difference below 0.001, start value). The display scale is fixed, so equal values look equal.

**Limits**

- All images of a series lie within 10 km of the anchor (start value). Beyond that the flat reference plane is more than 8 m off the Earth's surface.
- The limits for geometry and region apply to each image, measured from the series' path and from the aircraft's position at the first image.
- The aircraft may have flown on meanwhile; the series deliberately ignores that. The result carries the notice `sar.series` with the time of the geometry.
- A road that winds is no problem, since each image may have its own orientation. But two images turned differently share no pixel grid: they agree in shadows and content, not pixel by pixel.

Imaging a line stays the application's task; the library offers no such function.

## Tests

| Case | Expected |
| --- | --- |
| Two adjoining squares in a series, and one image that covers both | Both halves equal the large image, also with speckle |
| The same two squares requested in the opposite order, and at the same time | The same pixels |
| Two squares of a series that overlap by 20 m | Equal values in the overlap |
| Two adjoining squares without a series, a building and a wood across the shared edge | The same objects, heights, trees and cars in both scenes; pixels are not compared |
| The same, aircraft moved between the requests | The same content; shadow directions differ by the calculated angle |
| One square on each side of the border of the detailed terrain | Without a series: notice. With a series: refused |
| Lake that extends beyond both squares | The same water level |
| Point request with a slant range that is 500 m too long | The point is the centre; the difference of 500 m is reported |
| Orientation 0, 45 and look direction minus 90 | A marker object appears at the place calculated from the corners, within one pixel; the shadow points away from the radar each time |
