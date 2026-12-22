# SAR pipeline

classification: [ATTN-PUBLIC]

- **Scope:** How does an area become a SAR image, through which stages and interfaces, and what does it cost?
- **Keywords:** SAR, ray tracing, BVH, height field, virtual path, margins, coverage, tiling, memory, cancellation, cost, graphics card, IRayTracer
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [requirements, "SAR images"](../../../../docs/02-requirements.md); [note 42](../42-radar-products-sar-geometry.md); papers linked in place, read 2026-12-22 (abstracts and the parts quoted by the search service, not every full text); arithmetic on this page

Proposed, except where marked as decided. What a hit contributes to the image is on [55-sar-image-formation.md](55-sar-image-formation.md).

## Approach

Published simulators of this kind compute the image directly from the geometry, without raw radar signals. Balz, Hammer and Auer compared three of them ([2015](https://elib.dlr.de/94312/1/Balz_Hammer_Auer_2015.pdf)): RaySAR and CohRaS trace rays, SARViz draws triangles on the graphics card. They conclude that drawing is enough for layover and shadow studies, that multiple reflections call for ray tracing, and that most applications work best with ray tracing. They also name a limit of the whole class: moving targets are not simulated correctly. The rule in [57-sar-moving-vehicles.md](57-sar-moving-vehicles.md) closes that gap for vehicles.

The requirement, correct geometry with simplified reflections, matches this class. So: **ray tracing, directly into the image.**

## From request to image

1. **Resolve** the point, slant range or polygon into a `SarArea`: a rectangle on the ground, in the radar's own grid or turned (see [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md)).
2. **Estimate** pixels, rays and memory. Refuse what exceeds the limits.
3. **Get the scene**, enlarged by margins (below).
4. **Build geometry:** terrain as a height field with a grid of surface classes; buildings, bridge decks and props as triangles with a search tree.
5. **Trace and accumulate** energy per pixel, block by block.
6. **Finish rows:** transfer to the turned grid if an orientation is given; noise floor, resolution and speckle, display scale.
7. **Deliver** rows to a sink, or collect them in a `SarImage`.

### Line by line along a virtual path

The image is made as if the radar flew a straight, level path past the area, at right angles to the direction of view. The path passes through the aircraft's real position at the time of the request, at its real altitude, and the centre of the area lies exactly abeam of that point. A series of images shares the path of its first image. Each image line belongs to one radar position on the path, and its rays fan out in the vertical plane at right angles to it. A hit's image position is its line and its distance to the radar.

- **The real heading is not used.** Altitude, distance and bearing of the radar fix the shadows, as the requirement asks, and they are exact. If the real course differs from the virtual path by more than 5 degrees, the product carries the notice `sar.virtual-path` with the angle. Refusing instead would reject most requests, since an aircraft is rarely abeam of the area at that moment.
- Images with a slanted view (squint) are outside the first version.
- Shadow, layover and foreshortening follow from distance and visibility alone. No special code for them exists.
- Lines are independent, which gives simple parallel work and simple blocks.
- **The speed on the virtual path** is the aircraft's real speed over ground. It has no effect on standing things; it matters for moving vehicles only.
- **Decided:** the first images show parked cars only. Moving vehicles follow and are required for the finished version. The design for them, and what the first image must already prepare, is on [57-sar-moving-vehicles.md](57-sar-moving-vehicles.md).

### Limits of the geometry

A request is refused, with the reason and the nearest valid value, if:

- the slant range is shorter than the radar's height above the ground;
- the near edge of the area reaches the point below the aircraft or lies beyond it;
- the angle between the beam and the vertical is below 10 or above 85 degrees anywhere in the area (start values, options);
- the area is not wholly inside the aircraft's region (see [40-simulation.md](40-simulation.md)).

### Margins around the area

Objects outside the area affect it. With *h* the greatest height of any object and *γ* the angle of the beam below the horizontal:

- **towards the radar:** objects up to *h / tan γ* away can throw their shadow into the area;
- **away from the radar:** tops up to *h · tan γ* away appear inside it, because they are nearer to the radar than the ground below them;
- **along the path:** the greatest distance over which a reflection between two surfaces is followed.

Moving vehicles can appear far from their true place. They have a larger search area of their own, on page 57.

The greatest height comes from the stored maximum of the map tiles around the area, before the scene is loaded.

Terrain counts as well: *h* includes the height of the ground above the lowest point of the area.

## Coverage: no false shadows

A fixed number of rays per pixel is not enough. In the example of [80-testing.md](80-testing.md) the beam points 16.7 degrees below the horizontal. On ground that falls away at 14 degrees only 2.7 degrees remain, and hits lie 6.1 times further apart than on flat ground: 1.53 m instead of 0.25 m, more than three pixels of 0.5 m. Those pixels are lit but would get no ray and look like shadow.

So the unit of work is not the ray but the **interval between two neighbouring rays** of a line. For each pair:

| Hits of the pair | Action |
| --- | --- |
| Both on the same flat face | **Lit interval.** Its energy is spread over all pixels between the two ranges |
| Both on the terrain, at most half a pixel apart in range | **Lit interval** |
| Anything else: different faces, terrain further apart, one ray without a hit | Trace a ray halfway and look at both halves, up to 6 times |
| Still different after 6 halvings | **An edge.** Each side belongs to its own surface, nothing is lit in between |

- A pixel is shadow only if no lit interval touches it.
- Shadow borders become up to 64 times sharper than the ray spacing, so the start spacing can stay coarse: 2 rays per pixel across and 2 lines per pixel along, measured on flat ground.
- **Limit:** after 6 halvings terrain is followed down to 0.26 degrees between beam and ground in the example. Anything flatter is treated as shadow; it would return almost nothing.
- Along the path, lines have a fixed distance, so there are no gaps in that direction.
- The extra rays appear at edges only. Assumed: 15 percent more, to be measured.

Two alternatives were rejected. More rays everywhere costs the most where nothing is gained, and any fixed number fails on a slope that is steep enough. Filling dark pixels afterwards cannot tell a gap from a real shadow.

## The ray-tracing interface

```csharp
public readonly record struct Ray(Vector3 Origin, float MinimumDistance,
                                  Vector3 Direction, float MaximumDistance);   // 32 bytes
public readonly record struct RayHit(float Distance, uint PrimitiveId, float U, float V); // 16 bytes

public enum RayQuery { Nearest, AnyHit }

public interface IRayTracer {
    ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct);
}

public interface IRayScene : IAsyncDisposable {
    int PreferredBatchSize { get; }
    ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits,
                         RayQuery query, CancellationToken ct);
}
```

- **The cut is at batches of rays.** Ray generation, coverage, reflection, accumulation and speckle are written once, in C#, for both versions. The tracer only answers what a ray hits.
- One call per ray would make a graphics card useless; batches of some ten thousand to a million rays suit it. The processor version completes a batch at once, without a task switch.
- **Halving fits batches:** each round collects the new rays of a whole block of lines into one batch. A block needs at most 7 rounds of first rays, then one for reflections and one for return paths.
- A ray and its hit take 48 bytes. A thousand million rays, the 5 km case below, move 48 GB to and from a graphics card in total. At an assumed 10 to 25 GB per second that is 2 to 5 seconds, acceptable next to minutes of processor work.
- **Alternative kept in reserve:** a coarser interface, "render this block", with the whole pipeline on the card. It is faster but doubles the physics in a second language. Revisit it if a measured prototype shows that the transfer dominates.

The two versions need not agree bit for bit. They must agree on the reference tests.

## The processor version

| Part | Technique | Why |
| --- | --- | --- |
| Buildings, bridges and props | Bounding volume hierarchy, built with binned surface area heuristic ([Wald 2007](https://doi.org/10.1109/RT.2007.4342588)) | The standard method; its paper reports over a million triangles per second on one core of its time |
| Ray and triangle | Watertight test ([Woop, Benthin, Wald 2013](https://jcgt.org/published/0002/01/05/)) | No ray slips between two adjoining triangles. A leak would show as a false bright spot inside a shadow. It needs slightly enlarged boxes in the tree |
| Terrain | Height field with a pyramid of maximum heights ([Tevs, Ihrke, Seidel 2008](https://doi.org/10.1145/1342250.1342279)) | 25 million cells take about 0.17 GB (heights plus a pyramid of minima and maxima). As triangles they would take several GB |
| Speed | Vector instructions from .NET, wider tree nodes | Second step, only if the measured speed calls for it |

- **Precision:** rays start where they enter the scene's bounds, computed in `double`, not at a radar 100 km away. The range of a hit is computed in `double` from the hit point and the radar position.
- **Ties** between two surfaces at the same distance go to the lower primitive number, so the answer does not depend on the shape of the tree. Primitives are numbered in the order of object identities, so it does not depend on the loaded area either.

## Large areas

Planning figures: 4 first rays per pixel, 2.5 rays in total per first ray for halving, reflections and return paths, 8 cores, and an **assumed** 1 million rays per second and core. That speed is a guess on the cautious side; no measurement exists yet.

| Area | Pixel | Pixels | Rays in total | Time | Whole image in 64-bit sums | As 32-bit result |
| --- | --- | --- | --- | --- | --- | --- |
| 1 x 1 km | 1 m | 1 million | 10 million | 1.3 s | 8 MB | 4 MB |
| 1 x 1 km | 0.5 m | 4 million | 40 million | 5 s | 32 MB | 16 MB |
| 1 x 1 km | 0.25 m | 16 million | 160 million | 20 s | 128 MB | 64 MB |
| 5 x 5 km | 0.5 m | 100 million | 1,000 million | 125 s | 800 MB | 400 MB |
| 5 x 5 km | 0.25 m | 400 million | 4,000 million | 500 s | 3.2 GB | 1.6 GB |

So cost grows with the pixel count, and halving the pixel size costs four times as much. What follows from it:

- **Blocks:** the image is worked on in blocks of consecutive lines (start value 64). Only blocks in progress hold 64-bit sums: at 20,000 pixels per line, about 10 MB each.
- **Reflections across block borders:** a double reflection can land some lines away. Such contributions go to the neighbouring block. A line is finished when every block within the greatest possible shift is done, plus the few lines that the resolution filter needs. With integer sums the order does not matter.
- **Streaming:** finished lines go to an `ISarImageSink` in order, so an image never has to fit in memory as a whole. The exception is a turned image (see [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md)).
- **Scene memory:** 5 x 5 km at the test place's building density (741 per square kilometre) is about 18,500 buildings. At an assumed 40 triangles each and 100 bytes per triangle, that is about 75 MB. The grid of surface classes takes 100 MB at 0.5 m.
- **Larger still:** because a line only sees a strip of the scene, the scene can be loaded strip by strip. The structure allows this; the first version does not include it and refuses such areas through its limits.
- **Cancellation** is checked between ray batches, also while the scene is loaded and the tree is built. Target: work stops within 250 ms.

## Public API

```csharp
public sealed class SarImager {
    public SarImager(ISceneSource scenes, ITargetSource? targets = null,
                     IPlatformSource? platforms = null, SarOptions? options = null, IRayTracer? tracer = null);

    public Task<Resolved<SarArea>> ResolveAsync(SarInputs inputs, PlatformState radar,
        SarSeries? series = null, CancellationToken ct = default);
    public SarEstimate Estimate(SarRequest request);     // pixels, rays, memory; no data access
    public Task<SarImage> RenderAsync(SarRequest request,
        IProgress<SarProgress>? progress = null, CancellationToken ct = default);
    public Task<ProductInfo> RenderAsync(SarRequest request, ISarImageSink sink,
        IProgress<SarProgress>? progress = null, CancellationToken ct = default);
}

public sealed record SarRequest {
    public required SarArea Area { get; init; }          // from a point, slant range or polygon
    public required double PixelSpacingMetres { get; init; }
    public double? ResolutionMetres { get; init; }       // default 1.5 x pixel spacing
    public int Looks { get; init; } = 4;
    public RangeProjection Projection { get; init; } = RangeProjection.Ground;
    public DateTimeOffset? Time { get; init; }           // centre of the exposure
    public SarExposure? Exposure { get; init; }          // default: from speed and resolution, page 57
    public ulong MeasurementSeed { get; init; }
    public SarSeries? Series { get; init; }              // from an earlier image, page 53
}
```

- `ResolveAsync` exists because slant range leads to a place only with the ground height there. How it works is on [55-sar-image-formation.md](55-sar-image-formation.md).
- `SarArea` keeps the `PlatformState` it was made with. So position, speed and region of the aircraft belong to the request and cannot change between the steps.
- `SarImage` holds the pixels, the `ProductInfo` with credits, a `SarPlacement` with exact corners and orientation, and an `ImageGrid` that converts between pixels and geographic positions.
- For a polygon, the image is the smallest rectangle around it in the given or default orientation. A mask marks the pixels outside it.

## Rejected alternatives

| Alternative | Reason |
| --- | --- |
| Simulating raw signals and focusing them | Highest realism and very high cost; the required realism does not need it |
| Drawing triangles per line instead of tracing the first hit | Fast, but gives no reflections between surfaces. May later speed up the first hit |
| Floating-point sums merged in a fixed order | Repeatable too, but forces threads to wait and depends on the block size |
| Terrain as triangles | Memory, see above |
| Shared geometry for repeated objects such as trees | Saves memory at the price of a second tree level. Add it if props dominate memory in the measurement |

## Open until measured

Rays per second, the share of extra rays at edges, and from both the size limits and the default pixel spacing. The second slice of [85-build-order.md](85-build-order.md) measures them.
