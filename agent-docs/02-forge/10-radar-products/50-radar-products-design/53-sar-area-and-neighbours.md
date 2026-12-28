# SAR area, orientation and neighbouring images

classification: [ATTN-PUBLIC]

- **Scope:** How is a SAR area placed and turned on the ground, and what makes neighbouring images match?
- **Keywords:** geo point, image centre, corners, orientation, look direction, neighbouring images, seam, series, fixed geometry, scene content, speckle at the edge
- **Status:** forge: active
- **Updated:** 2026-12-28
- **Sources:** [requirements, "SAR images"](../../../../docs/02-requirements.md); [50-sar-pipeline.md](50-sar-pipeline.md); [55-sar-image-formation.md](55-sar-image-formation.md); arithmetic on this page

**Decided:** the three ways to give an area, the square default, the returned corners and orientation, the optional orientation in the request, and that neighbouring images show the same things. How this is done was approved with this page on 2026-12-22.

## Placing the area

| Way | Needs | Look direction |
| --- | --- | --- |
| Point | Image centre, swath width | From the aircraft to the point |
| Slant range | Slant range, swath width, centre direction with its reference | The centre direction |
| Polygon | Four corners | From the aircraft to the polygon's centre |

With a point, the aircraft's position already fixes range and direction. If the caller gives a slant range or a direction as well, **the point wins**, and the result reports the given value, the calculated value and the difference. Refusing contradictory values was considered: it would reject requests because the aircraft has moved a little since the caller calculated the range.

**Precedence comes before checking.** The way is chosen first: polygon, else point, else slant range. Only the values that this way uses are checked for being possible. So a slant range that would be impossible on its own does not spoil a point request; it is only reported. A number that is not finite is always refused, and so are a point and a polygon together.

**The point is the exact centre.** The image's size is rounded up to whole pixels evenly on both sides, so the centre does not move. Up to 0.1 pixel of the area may stick out before another pixel is added (start value); otherwise the Earth's curvature would now and then give a 100 m image one pixel more. The one exception is a series, whose images share a pixel grid: there the centre moves by at most half a pixel in each direction, and the result reports by how much. In a **slant-range image** the point is not in the middle column, because equal steps on the ground are not equal steps in range: in the example of note 42 the middle column lies at 142.13 m and the point at 141.42 m. `ImageGrid` gives its column.

## Orientation

**The look direction and the orientation are two things.** The look direction follows from aircraft and area; it sets shadows and layover, and no request can turn it by wishing. The orientation only says how the picture's rectangle lies on the ground.

- `OrientationDegrees` is the direction on the ground of the picture's upper edge side ("up"), clockwise from true north. "Right" is 90 degrees further clockwise. So the picture is always a turned map, never a mirrored one.
- **The length along the path is the side in the direction "up", the swath width the side to the right.** For images along a road, the orientation is the bearing of the road segment.
- **Default:** look direction minus 90 degrees. Then "up" lies along the flight path and columns run from near to far. This is the radar's own grid.
- Orientation 0 gives a picture with north at the top.
- **Directions at the radar and at the area differ, because north turns.** Looking east over 100 km at 50 degrees north, the same line runs at 90.00 degrees at the radar and 91.07 degrees at the area. With the value of the wrong end the area would lie 1.9 km off abeam. So the requested centre direction, the aircraft's nose and `DirectionDifferenceDegrees` count at the radar. `LookDirectionDegrees`, `OrientationDegrees` and the direction of the path count at the area, from north at the anchor, for all images of a series.
- It is accepted with all three ways. With a polygon, the image is the smallest rectangle in that orientation around the four corners.
- It always counts from true north, because it describes the ground and not the aircraft.

### How a turned image is made

1. Calculate energy in the radar's grid, as always, but only on the section of each line that the turned rectangle covers, plus the margins.
2. Transfer the sums to the picture's grid by bilinear interpolation. Shadow pixels take part with the value they have, 0, so dark areas stay dark and their edges are as soft as those of bright ones.
3. The mask is not interpolated. Each picture pixel takes the mask of the nearest pixel in the radar's grid; "outside the polygon" is determined anew from the corners.
4. Apply noise, resolution and speckle in the picture's grid. The resolution cell is equally large in both directions, so it does not matter that the grid is turned.

The radar's grid is calculated 2 pixels beyond the turned rectangle plus the reach of the resolution filter, so every picture pixel has all its neighbours. This border belongs to the **requested** area of the scene request, not to the margins (see [20-shared-types.md](20-shared-types.md)). **A finished image has no pixels without data:** if the area's ground is incomplete, the request fails or falls back before tracing (see [35-height-and-terrain-rules.md](35-height-and-terrain-rules.md)).

**Cost:**

| | Radar's own grid | Turned by 45 degrees |
| --- | --- | --- |
| Rays | 1 | about 1, plus the margins; only the covered section of each line is traced |
| Image lines | 1 | up to 1.41 times as many, each shorter on average |
| Memory | Blocks in progress | The whole image as 32-bit values, 400 MB for 5 x 5 km at 0.5 m plus 100 MB for the mask, because a finished row needs nearly all lines |
| Sharpness | - | Slightly softer before the resolution filter, which is wider than the interpolation |

`Estimate` includes this. Slant-range output exists only in the radar's own grid; an orientation is refused there.

Adding up directly in the turned grid was rejected: lines and pixels then cross at an angle and leave a visible pattern of brighter and darker pixels.

## What the result reports

```csharp
public sealed record SarPlacement {
    public required GeoQuad Corners { get; init; }              // outer edges of the corner pixels
    public required GeoPoint Centre { get; init; }
    public required double OrientationDegrees { get; init; }
    public required double LookDirectionDegrees { get; init; }    // at the area
    public required double SlantRangeMetres { get; init; }      // calculated, to the centre
    public double? RequestedSlantRangeMetres { get; init; }
    public double? SlantRangeDifferenceMetres { get; init; }    // requested minus calculated
    public double? DirectionDifferenceDegrees { get; init; }     // at the radar
    public double CentreShiftMetres { get; init; }              // 0 without a series
    public required SarSeries Series { get; init; }             // see below
}
```

- The corners are those of the finished picture, not of the request.
- **For a slant-range image** they are the corners of the ground area it covers. The pixels between them are not evenly spaced on the ground, so four corners do not describe it: positions come from `ImageGrid`, which converts any pixel to the ground and back in both projections.
- They lie on the reference height of page 55. On sloping ground a point at the picture's edge can differ from them, as page 55 explains.

## What "match" means

### The content always matches

"Content" means the objects: buildings with heights and roofs, bridges, trees, cars. The height of the ground below them comes from the terrain source, and two free requests can use different ones; see the end of this section.

Two images show the same buildings with the same heights and roofs, the same bridges, trees and parked cars, in any order of requests and without any setting. The rule behind it:

> Everything in a scene depends on the object itself or on a fixed grid on the Earth, never on the requested area.

| What could break it | Rule |
| --- | --- |
| Trees and cars generated from a clipped area | They are generated per fixed cell of 100 m on the Earth, from the world seed, the cell and the `FeatureId` of the complete area, and kept if they lie inside that area. The request then only selects |
| Objects cut at the scene's edge | Never cut. An object that touches the enlarged scene is loaded whole |
| Different level of detail | `Sar` always asks for single objects and never for merged built-up areas |
| Height of a building's base | From the ground under the whole footprint, also outside the scene, with the source, spacing and corner heights of the scene's terrain (see [35-height-and-terrain-rules.md](35-height-and-terrain-rules.md)). Scenes with different frames or spacings can therefore differ slightly in the base |
| Water level | From the whole water body's shore, as far as the source has data, not from the visible part. Calculated once per water body and source |
| Bridges | From both ends of the whole bridge and from everything it crosses, also outside the scene |
| Ground estimated from a surface model | On the source's own cells, with a margin as wide as the search; cells far from open ground read a second, wider margin |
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
    public required SceneSettings Scene { get; init; }   // TerrainOrigin, policy, rule and data versions
}

public sealed record SarGeometry(
    PlatformState Radar,                                 // with its time and region
    double PathDirectionDegrees, bool LooksRight,
    GeoPoint Anchor, double ReferenceHeightMetres,
    double? PathSpeedMetresPerSecond);                   // null: unknown, see page 57

public sealed record SceneSettings {
    public TerrainOrigin? Terrain { get; init; }         // null until the terrain is known
    public SurfaceModelPolicy? SurfacePolicy { get; init; }
    public ImmutableArray<string> Profiles { get; init; } = [];
    public ImmutableArray<DataVersion> DataVersions { get; init; } = [];
}

public sealed record DataVersion(string SourceId, string DatasetVersion);
```

Every resolved area contains its `SarSeries`, already before an image is made. **The application passes it on when it resolves the next area**, which then lies on the same virtual path:

```csharp
var first  = await imager.ResolveAsync(InputsFor(points[0]), "radar-1");
var series = first.Value.Series;
foreach (var point in points.Skip(1))
    areas.Add(await imager.ResolveAsync(InputsFor(point), series));   // then render in any order
```

- Passing the series replaces radar and time, so neither can be given a second time.
- Inside a series an area is given by point or polygon. A slant range with a direction would place a new line of sight and is refused.

**Why this has no seams:** the virtual path is a straight line. Along it, each image line has its own radar position at a right angle. A point on the ground is therefore seen from the same place, whichever image it falls into. Distance and angle of incidence do change across a series, as they do across one large image. This works in every direction: along the path the lines continue, and across it only the distance grows.

What the series fixes:

| Fixed | Effect at the edge |
| --- | --- |
| Path, look direction, altitude | Same shadows and layover |
| Reference height and anchor | Same position for the same point, same terrain grid |
| Pixel grid, counted from the anchor | Pixels of two images coincide if spacing and orientation are equal. If the centres are a whole number of pixels apart, squares touch exactly |
| Lines and ray angles, counted from the path; the heights where rays start, counted from the reference height (see [50-sar-pipeline.md](50-sar-pipeline.md)) | The same rays hit the same places, whatever stands elsewhere in the two scenes |
| Numbering of objects by identity | Ties between surfaces are decided the same way |
| Time and path speed | Moving vehicles and their echoes agree as well. The duration follows from the anchor's distance and the resolution, so it is equal for equal resolution |
| Terrain source, policy, versions | No change of source. If the source does not cover the next area, or the data were refreshed, the request is refused |

**Speckle continues across the edge.** In a series its random numbers count from the anchor's pixel grid and use the series' geometry instead of the request's own. The filter reads a few pixels beyond the edge, so it sees the same surroundings from both sides. Without a series, speckle in two images is independent, as between two real images; its strength is the same, but the grain does not continue.

**Promise:** where two images of a series with the same pixel spacing, resolution, looks, orientation, exposure and measurement seed overlap, their values are equal except for rounding (relative difference below 0.001, start value). The display scale is fixed, so equal values look equal. **This holds for images made by `processor/1`.**

### Series and graphics card

**Decided on 2026-12-28:** as soon as an image from the graphics card takes part, the tolerance of milestone M7 holds instead: 0.13 dB for the 99th percentile of the difference per pixel, above the noise floor, and 0.001 % of the pixels for the shadow mask.

| Two images of a series | Where they overlap |
| --- | --- |
| Both `processor/1` | The strict promise |
| One `processor/1`, one `vulkan/1` | The tolerance. In the trial the shadow mask was the same and 99 % of the pixels differed by at most 0.0013 dB, but about one in a thousand by more than the strict promise allows (0.004 dB), and single ones by up to 6.2 dB |
| Both `vulkan/1` | The tolerance; measured below. Need not be equal in every pixel, because a card has no fixed rule for ties |

- **Content, geometry and speckle are not affected.** They are not made by the tracer. A seam should not be visible, but single pixels can differ. Measured on 2026-12-28 with real data, two images of 1 x 1 km that share half their ground, both from the card: 352 of 1.3 million pixels above the noise floor differ, by 0.01 dB at most, and none in the shadow mask. With one of the two from the processor, 99 % are within 0.002 dB.
- **Who needs equal pixels uses the processor for the whole series:** a `SarImager` without a tracer makes every image with `processor/1`. A backend that needs both keeps two imagers. `MaxConcurrentImages` then counts for each of them.
- **The library does not tie a series to a tracer,** and does not refuse a mixture. The card can fail between two images, and a refusal would be worse than a difference that is hardly visible. `SarImage.Tracer` and `SarImageHeader.Tracer` show which one made an image.
- **Rejected: a rule for ties on the card.** The card would have to report every hit at nearly the same distance to the shader. That costs speed, and rounding would still decide some ties differently.

The guide gets this with slice C2, in these words:

> Neighbouring images of a series are equal where they overlap if the processor made both. An image from the graphics card can differ slightly from its neighbour: hardly visible, but not equal in every pixel. If you compare pixels or join images exactly, make the whole series with a `SarImager` that was created without a graphics-card tracer. `SarImage.Tracer` says which one made an image.

**Limits**

- **Every corner of every image lies within 14 km of the anchor.** The limit counts to the farthest corner, not to the centre. With the margins the scene stays within about 16 km. Up to there a `float` resolves 1 mm; where wide margins lead beyond it, 2 mm, which does no harm. The Earth's curvature sets no limit, because the conversion follows it (see [55-sar-image-formation.md](55-sar-image-formation.md)): with a flat plane, ground at the far corner would be up to 4.3 m out of place.
- The limits for geometry and region apply to each image, measured from the series' path and from the aircraft's position at the first image.
- The aircraft may have flown on meanwhile; the series deliberately ignores that. The result carries the notice `sar.series` with the time of the geometry.
- A road that winds is no problem, since each image may have its own orientation. But two images turned differently share no pixel grid: they agree in shadows and content, not pixel by pixel.

Imaging a line stays the application's task; the library offers no such function.

## Tests

| Case | Expected |
| --- | --- |
| A series taken from a resolved area beforehand; two adjoining squares in it, and one image that covers both | Both halves equal the large image, also with speckle |
| The same two squares, **with the same series**, requested in the opposite order, and at the same time | The same pixels |
| Two squares of a series that overlap by 20 m | Equal values in the overlap |
| The same, once both from the graphics card and once one from each tracer | Within the tolerance of M7. On a PC with a card, in slice C2 |
| The same image, with a mast of 200, 600 and 1,200 m outside it that casts no shadow into it | The same pixels as without the mast |
| Two adjoining squares without a series, a building and a wood across the shared edge | The same objects, heights, trees and cars in both scenes; the ground under trees and cars within 1 cm, because each scene has a terrain grid of its own; pixels are not compared |
| The same, aircraft moved between the requests | The same content; shadow directions differ by the calculated angle |
| One square on each side of the border of the detailed terrain | Without a series: notice. With a series: refused |
| Lake that extends beyond both squares | The same water level |
| Point request with a slant range that is 500 m too long | The point is the centre; the difference of 500 m is reported |
| Point request with a slant range shorter than the radar's height | The point is the centre; the difference is reported; no refusal |
| Point request, width not a whole number of pixels | Centre of the four corners equals the point within 1 mm; in a series within half a pixel, and reported |
| Polygon with orientation 30 degrees | Smallest rectangle in that orientation; the mask follows the polygon |
| Turned image with a shadow and a polygon | Mask values only of the defined kinds; the shadow's edge within one pixel of the unturned image |
| Ground markers at the anchor and at a corner 14 km away, on a curved Earth | Each at its place on the map within one pixel. With a flat reference plane the far one must fail |
| Orientation 0, 45 and look direction minus 90 | A marker object appears at the place calculated from the corners, within one pixel; the shadow points away from the radar each time |
