# SAR pipeline

classification: [ATTN-PUBLIC]

- **Scope:** How does an area become a SAR image, and what does it cost?
- **Keywords:** SAR, ray tracing, BVH, height field, zero-Doppler, double bounce, tiling, memory, cancellation, cost, graphics card, IRayTracer
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [requirements, "SAR images"](../../../../docs/02-requirements.md); papers linked in place, read 2026-12-22 (abstracts and the parts quoted by the search service, not every full text)

Proposed. The formulas for reflection, speckle and resolution belong to part B. This page fixes the structure they plug into.

## Approach

Published simulators of this kind compute the image directly from the geometry, without raw radar signals. Balz, Hammer and Auer compared three of them ([2015](https://elib.dlr.de/94312/1/Balz_Hammer_Auer_2015.pdf)): RaySAR and CohRaS trace rays, SARViz draws triangles on the graphics card. They conclude that drawing is enough for layover and shadow studies, that multiple reflections call for ray tracing, and that most applications work best with ray tracing. They also name the limit of the whole class: moving targets cannot be simulated correctly.

The requirement, correct geometry with simplified reflections, matches this class. So: **ray tracing, directly into the image.**

## From request to image

1. **Resolve** the polygon, or slant range and swath width, into a `SarArea`: centre, extent along and across the flight path, radar position.
2. **Estimate** pixels, rays and memory. Refuse what exceeds the limits.
3. **Get the scene**, enlarged by margins (below).
4. **Build geometry:** terrain as a height field, buildings and props as triangles with a search tree.
5. **Trace and accumulate** energy per pixel, block by block.
6. **Finish rows:** resolution, noise floor, speckle, scaling.
7. **Deliver** rows to a sink, or collect them in a `SarImage`.

### Line by line along the flight path

The radar flies a straight line past the area, at right angles to the direction of view. Each image line belongs to one radar position on that path, and its rays fan out in the vertical plane at right angles to the path. A hit's image position is its line and its distance to the radar.

- Shadow, layover and foreshortening follow from distance and visibility alone. No special code for them exists.
- Lines are independent, which gives simple parallel work and simple blocks.
- Views that are not at right angles to the path are outside the first version.

### Margins around the area

Objects outside the area affect it. With *h* the greatest height of any object and *γ* the angle of the beam below the horizontal:

- **towards the radar:** objects up to *h / tan γ* away can throw their shadow into the area;
- **away from the radar:** tops up to *h · tan γ* away appear inside it, because they are nearer to the radar than the ground below them;
- **along the path:** the greatest distance over which a reflection between two surfaces is followed.

### Sampling

Rays are spaced so that every pixel of open ground receives several (proposed: 2 by 2). Too few would leave unlit pixels that look like shadow. A pixel counts as shadow only if none of its rays arrive.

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

- **The cut is at batches of rays.** Ray generation, reflection, accumulation and speckle are written once, in C#, for both versions. The tracer only answers what a ray hits.
- One call per ray would make a graphics card useless; batches of some ten thousand to a million rays suit it. The processor version completes a batch at once, without a task switch.
- A ray and its hit take 48 bytes. A thousand million rays, the 5 km case below, move 48 GB to and from a graphics card in total. At an assumed 10 to 25 GB per second that is 2 to 5 seconds, acceptable next to minutes of processor work.
- **Alternative kept in reserve:** a coarser interface, "render this block", with the whole pipeline on the card. It is faster but doubles the physics in a second language. Revisit it if a measured prototype shows that the transfer dominates.

The two versions need not agree bit for bit. They must agree on the reference tests.

## The processor version

| Part | Technique | Why |
| --- | --- | --- |
| Buildings and props | Bounding volume hierarchy, built with binned surface area heuristic ([Wald 2007](https://doi.org/10.1109/RT.2007.4342588)) | The standard method; its paper reports over a million triangles per second on one core of its time |
| Ray and triangle | Watertight test ([Woop, Benthin, Wald 2013](https://jcgt.org/published/0002/01/05/)) | No ray slips between two adjoining triangles. A leak would show as a false bright spot inside a shadow. It needs slightly enlarged boxes in the tree |
| Terrain | Height field with a pyramid of maximum heights ([Tevs, Ihrke, Seidel 2008](https://doi.org/10.1145/1342250.1342279)) | 25 million cells take about 0.17 GB (heights plus a pyramid of minima and maxima). As triangles they would take several GB |
| Speed | Vector instructions from .NET, wider tree nodes | Second step, only if the measured speed calls for it |

- **Precision:** rays start where they enter the scene's bounds, computed in `double`, not at a radar 100 km away. The range of a hit is computed in `double` from the hit point and the radar position.
- **Ties** between two surfaces at the same distance go to the lower primitive number, so the answer does not depend on the shape of the tree.

## Accumulation that does not depend on threads

Each hit adds energy to one pixel. Floating-point sums change with the order of additions, so threads would make the image vary from run to run. **Pixels therefore accumulate in 64-bit integers**, scaled by a fixed factor. Integer addition gives the same sum in any order.

A factor of 2^32 leaves room for about 93 dB above the unit value and 96 dB below it, more than the expected range of an image. Part B confirms this with the reflection values.

## Large areas

Planning figures: 4 primary rays per pixel, 2.5 rays in total per primary ray for reflections and return paths, 8 cores, and an **assumed** 1 million rays per second and core. That speed is a guess on the cautious side; no measurement exists yet.

| Area | Pixel | Pixels | Rays in total | Time | Whole image in 64-bit sums | As 32-bit result |
| --- | --- | --- | --- | --- | --- | --- |
| 1 x 1 km | 1 m | 1 million | 10 million | 1.3 s | 8 MB | 4 MB |
| 1 x 1 km | 0.5 m | 4 million | 40 million | 5 s | 32 MB | 16 MB |
| 1 x 1 km | 0.25 m | 16 million | 160 million | 20 s | 128 MB | 64 MB |
| 5 x 5 km | 0.5 m | 100 million | 1,000 million | 125 s | 800 MB | 400 MB |
| 5 x 5 km | 0.25 m | 400 million | 4,000 million | 500 s | 3.2 GB | 1.6 GB |

So cost grows with the pixel count, and halving the pixel size costs four times as much. What follows from it:

- **Blocks:** the image is worked on in blocks of consecutive lines (start value 64). Only blocks in progress hold 64-bit sums: at 20,000 pixels per line, about 10 MB each.
- **Reflections across block borders:** a double reflection can land some lines away. Such contributions go to the neighbouring block. A line is finished when every block within the greatest possible shift is done. With integer sums the order does not matter.
- **Streaming:** finished lines go to an `ISarImageSink` in order, so an image never has to fit in memory as a whole.
- **Scene memory:** 5 x 5 km at the test place's building density (741 per square kilometre) is about 18,500 buildings. At an assumed 40 triangles each and 100 bytes per triangle, that is about 75 MB, less than the terrain.
- **Larger still:** because a line only sees a strip of the scene, the scene can be loaded strip by strip. The structure allows this; the first version does not include it and refuses such areas through its limits.
- **Cancellation** is checked between ray batches, also while the scene is loaded and the tree is built. Target: work stops within 250 ms.
- **Fixed brightness scale by default.** An automatic scale needs the whole image first, which contradicts streaming. If wanted, it comes from a coarse preview pass.

## Public API

```csharp
public sealed class SarImager {
    public SarImager(ISceneSource scenes, SarOptions? options = null, IRayTracer? tracer = null);

    public SarEstimate Estimate(SarRequest request);     // pixels, rays, memory; no data access
    public Task<SarImage> RenderAsync(SarRequest request,
        IProgress<SarProgress>? progress = null, CancellationToken ct = default);
    public Task<ProductInfo> RenderAsync(SarRequest request, ISarImageSink sink,
        IProgress<SarProgress>? progress = null, CancellationToken ct = default);
}

public sealed record SarRequest {
    public required SarArea Area { get; init; }          // from a polygon or the four inputs
    public required double PixelSpacingMetres { get; init; }
    public DateTimeOffset? Time { get; init; }
    public ulong Seed { get; init; }
}
```

- `SarImage` holds the pixels, the `ProductInfo` with credits, and an `ImageGrid` that converts between pixels and geographic positions, so that a frontend can lay the image on a map.
- The image is the rectangle around the polygon. A mask marks the pixels outside it.
- Moving targets are not drawn, for the reason given under "Approach". Parked cars are.

## Rejected alternatives

| Alternative | Reason |
| --- | --- |
| Simulating raw signals and focusing them | Highest realism and very high cost; the required realism does not need it |
| Drawing triangles per line instead of tracing the first hit | Fast, but gives no reflections between surfaces. May later speed up the first hit |
| Floating-point sums merged in a fixed order | Repeatable too, but forces threads to wait and depends on the block size |
| Terrain as triangles | Memory, see above |
| Shared geometry for repeated objects such as trees | Saves memory at the price of a second tree level. Add it if props dominate memory in the measurement |

## Left for part B

- Reflection by surface class and angle, single and double reflections, trees as partly transparent.
- Image position of a double reflection, resolution against pixel spacing, noise floor, speckle.
- Image orientation, slant or ground range, output formats, default brightness scale.
- Limits and default pixel spacing, once the first slice has measured the rays per second.
