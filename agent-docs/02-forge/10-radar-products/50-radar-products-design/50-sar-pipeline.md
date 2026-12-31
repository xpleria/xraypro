# SAR pipeline

classification: [ATTN-PUBLIC]

- **Scope:** How does an area become a SAR image, through which stages and interfaces, and what does it cost?
- **Keywords:** SAR, ray tracing, BVH, height field, virtual path, margins, coverage, tiling, memory, cancellation, cost, graphics card, IRayTracer
- **Status:** forge: active
- **Updated:** 2026-12-31
- **Sources:** [requirements, "SAR images"](../../../../docs/02-requirements.md); [note 42](../42-radar-products-sar-geometry.md); papers linked in place, read 2026-12-22 (abstracts and the parts quoted by the search service, not every full text); arithmetic on this page

Approved on 2026-12-22. The graphics-card version was decided on 2026-12-28, see [below](#the-graphics-card-version). What a hit contributes to the image is on [55-sar-image-formation.md](55-sar-image-formation.md).

## Approach

Published simulators of this kind compute the image directly from the geometry, without raw radar signals. Balz, Hammer and Auer compared three of them ([2015](https://elib.dlr.de/94312/1/Balz_Hammer_Auer_2015.pdf)): RaySAR and CohRaS trace rays, SARViz draws triangles on the graphics card. They conclude that drawing is enough for layover and shadow studies, that multiple reflections call for ray tracing, and that most applications work best with ray tracing. They also name a limit of the whole class: moving targets are not simulated correctly. The rule in [57-sar-moving-vehicles.md](57-sar-moving-vehicles.md) closes that gap for vehicles.

The requirement, correct geometry with simplified reflections, matches this class. So: **ray tracing, directly into the image.**

## From request to image

1. **Resolve** the point, slant range or polygon into a `SarArea`: a rectangle on the ground, in the radar's own grid or turned (see [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md)).
2. **Estimate** pixels, expected rays and memory. Refuse what exceeds the limits, now and again when the scene is known (see "Expected and greatest cost").
3. **Get the scene**, enlarged by margins (below).
4. **Build geometry:** terrain as a height field with a grid of surface classes; buildings, bridge decks and props as triangles with a search tree.
5. **Trace and accumulate** energy per pixel, block by block.
6. **Finish rows:** transfer to the turned grid if an orientation is given; noise floor, resolution and speckle, display scale.
7. **Deliver** rows to a sink, or collect them in a `SarImage`.

### Shapes and materials

- **Material cells** are as large as an image pixel and lie at whole multiples of that size from the frame's origin. So two images of a series give the same place the same material. They are stored as squares: one of a single material is one value whatever its size, any other is divided into four, down to tiles of 16 x 16 cells. The memory therefore follows the length of the outlines, and small pixels on wide terrain are no problem.
- **Standing objects** reach a little into the ground, so that no gap opens below them on a slope.
- **Cars are plain boxes,** parked and moving ones alike: a standing vehicle must give the same pixels either way ([80-testing.md](80-testing.md)).
- **Trees, wind turbines and windmills** have the exact place, direction and size. The proportions within are invented.

### Line by line along a virtual path

The image is made as if the radar flew a straight, level path past the area, at right angles to the direction of view. The path passes through the aircraft's real position at the time of the request, at its real altitude, and the centre of the area lies exactly abeam of that point. A series of images shares the path of its first image. Each image line belongs to one radar position on the path, and its rays fan out in the vertical plane at right angles to it. A hit's image position is its line and its distance to the radar.

- **The real heading is not used.** Altitude, distance and bearing of the radar fix the shadows, as the requirement asks, and they are exact. If the real course differs from the virtual path by more than 5 degrees, the product carries the notice `sar.virtual-path` with the angle. Refusing instead would reject most requests, since an aircraft is rarely abeam of the area at that moment.
- **Level means the same height above sea level at every line.** A line that is straight in the anchor's frame would be 13 m higher after 13 km.
- **The reported slant range counts from the point on the path abeam of the picture's centre,** in the first image as in a series. For an uneven polygon the rectangle's centre is not the anchor, so the aircraft's real position would give a different, wrong value.
- Images with a slanted view (squint) are outside the first version.
- Shadow, layover and foreshortening follow from distance and visibility alone. No special code for them exists.
- Lines are independent, which gives simple parallel work and simple blocks.
- **The speed on the virtual path** is the aircraft's real speed over ground. It has no effect on standing things; it matters for moving vehicles only.
- **Decided:** the first images show parked cars only. Moving vehicles follow and are required for the finished version. The design for them, and what the first image must already prepare, is on [57-sar-moving-vehicles.md](57-sar-moving-vehicles.md).

### Limits of the geometry

A request is refused, with the reason and the nearest valid value, if:

- the slant range is shorter than the radar's height above the ground;
- the near edge of the area reaches the point below the aircraft or lies beyond it;
- the elevation of the radar above the reference height is not positive;
- the angle between the beam and the vertical is below 10 or above 85 degrees anywhere in the area (start values, options);
- the area is not wholly inside the aircraft's region (see [40-simulation.md](40-simulation.md)).

### Margins around the area

Objects outside the area affect it. Let *z_low* be the lowest ground and *z_top* the highest top in and around the area, and *z₀* the reference height of the image. The distances count on the ground from the point below the radar.

**The margins are calculated on the curved Earth,** in the vertical plane of the line and with the radius of [55-sar-image-formation.md](55-sar-image-formation.md). Far away the beam meets the ground at a flatter angle than on a flat Earth, so shadows are longer: 1,086 m instead of 1,000 m for a top of 100 m, seen from 10,000 m height at 100 km.

- **Towards the radar, two steps, one after the other:**
  1. **Low ground:** ground below *z₀* is farther from the radar than the reference surface at the same place, so it appears farther away. Ground in front of the area can thus appear inside it. Find the place nearest to the radar where ground at *z_low* appears at the near edge. If *z_low* is not below *z₀*, that is the near edge itself; if there is no such place, the margin reaches to the point below the radar.
  2. **Shadows:** from that place, follow the beam back towards the radar until it is at the height *z_top*. An object there can still put the place into shadow. The margin reaches to that point. If *z_top* is not below the radar, it reaches to the point below the radar.
- **Away from the radar:** to the place where a top at *z_top* is as far from the radar as the reference surface at the far edge. Tops up to there appear inside, because they are nearer to the radar than the ground below them. For this margin *z_top* counts at most as high as the radar: a top there reaches farthest, a higher one less far. (On the curved Earth the farthest top is a little lower, where the beam runs level.)
- **Along the path:** the greatest distance over which a reflection between two surfaces is followed. The same distance is added towards the radar, where the second surface can lie.

Moving vehicles can appear far from their true place. They have a larger search area of their own, on page 57.

The greatest and the lowest height come from `ISceneSource.GetHeightExtentAsync`, before the scene is loaded. They are heights above sea level; the Earth's curvature within the area is allowed for when they are turned into heights in the scene's frame. Bounds that are too wide cost time and memory, but change no pixel.

**The area shrinks, it never grows.** `Sar` starts with the widest area that can matter: from the point below the radar to the place where a top at the radar's height still appears at the far edge. It asks for the heights there, calculates the margins from them, asks again for the smaller area, and so on. Every area on the way holds everything that affects a pixel, so any of them is right. It stops when a round makes the area less than a tenth smaller, or after 8 rounds (start values).

- **Why not the other way round:** heights of the image alone say nothing about what stands in front of it. On level ground the margin would be 0, and a building of 20 m that ends 20 m in front of the near edge would never be loaded. With the radar 3,000 m high and 10 km away, its shadow reaches 47 m into the image.
- **The first question can cover 100 km,** so the answer must come from stored extremes and not from loaded terrain (see [30-data-sources.md](30-data-sources.md)).

The highest top includes terrain: a hill is a top like any other.

**The two steps must be added.** Taking the larger one is not enough, because an object can put low ground in front of the area into shadow. Radar 3,000 m high, near edge at 1,732 m, lowest ground 20 m below *z₀*, highest top 30 m above it: the low ground reaches 35.1 m in front of the edge and the shadow there 28.1 m further, together 63.2 m.

**For a flat Earth, as an approximation for the reader.** With *H₀* the radar's height above *z₀*, *H* its height above *z_low*, *e = z₀ − z_low* and *h = z_top − z_low*:

- low ground: *d_low = √(d_near² − 2 · H₀ · e − e²)*. With *H₀* = 3,000 m and 20 m of drop that is 6 m in front of the edge in the example of [80-testing.md](80-testing.md), 35 m at 30 degrees from the vertical and 130 m at 10 degrees.
- shadow: *h · d_low / H*. The angle is taken where the shadow ends, not at the object. For the box of page 80 and an area that starts at the end of its shadow, this gives 67.11 m, exactly the shadow's length; on the curved Earth it is 67.32 m.
- away from the radar: about *(z_top − z₀) · H₀ / d_far*, a little too much on the curved Earth.

**The rays reach as far as the places they must hit.** The same holds for them: how far in front of or behind a place a ray meets the reference surface is calculated on the curved Earth.

**Limit:** rays end one degree below the horizontal. A top that is almost as high as the radar, or higher, can therefore be missing at the far edge. If the highest top in the loaded area reaches above that ray, the product carries the notice `sar.high-top`.

## Coverage: no false shadows

A fixed number of rays per pixel is not enough. In the example of [80-testing.md](80-testing.md) the beam points 16.7 degrees below the horizontal. On ground that falls away at 14 degrees only 2.7 degrees remain. In the image, neighbouring hits then lie 6.4 times further apart than on flat ground: 1.59 m instead of 0.25 m, more than three pixels of 0.5 m. Those pixels are lit but would get no ray and look like shadow.

So the unit of work is not the ray but the **interval between two neighbouring rays** of a line. For each pair:

| Hits of the pair | Action |
| --- | --- |
| Both on the same flat face, or in the same triangle of the terrain | **Lit interval.** Its energy is spread over all pixels between the two ranges |
| Both on the terrain, at most **one pixel** apart in the image | **Lit interval** |
| Anything else: different faces, terrain further apart, one ray without a hit | Trace a ray halfway and look at both halves, up to 6 times |
| Still different after 6 halvings | **An edge.** Each side belongs to its own surface, nothing is lit in between |

- A pixel is shadow only if no lit interval touches it.
- **The start spacing is half a pixel on flat ground**, in both directions: 2 rays per pixel across and 2 lines per pixel along. The limit of one pixel is twice that, so gentle slopes need no extra rays. In the image, the spacing on a slope *a* falling away is *tan γ / tan(γ − a)* times that on flat ground, with *γ* the angle of the beam below the horizontal. Up to a factor of 2 nothing is halved; at 16.7 degrees that is every slope below 8.2 degrees.
- Shadow borders of objects become up to 64 times sharper than the ray spacing.
- **What is lost:** a shadow that terrain throws on terrain can be missed if it is shorter than one pixel. The resolution filter is wider than that.
- **Limit:** after 6 halvings terrain is followed down to 0.13 degrees between beam and ground in the example. Anything flatter is treated as shadow; it would return almost nothing.
- Along the path, lines have a fixed distance, so there are no gaps in that direction.

Two alternatives were rejected. More rays everywhere costs the most where nothing is gained, and any fixed number fails on a slope that is steep enough. Filling dark pixels afterwards cannot tell a gap from a real shadow.

### The smallest object that is found

Two rays that hit the same ground say nothing about something narrow between them. An object is found for certain if

- along the path it is at least as wide as the line distance, **half a pixel**; and
- it is at least half a pixel deep in the viewing direction **and stands on level ground** (on a slope facing away the hits lie further apart), **or**, on any ground, it is at least *½ pixel · tan γ* high: 0.075 m in the example, 0.25 m at 45 degrees.

So at 0.5 m pixels no building, vehicle or wall of ordinary height is missed because of its height or thickness. Only things narrower than half a pixel **along the path** can be: posts, thin masts, a wall end-on. They appear or not depending on where a line falls, and then with the width of one line. This is repeatable, since the lines are fixed. The guide names it as a limit; a finer pixel is the remedy. Widening such objects artificially was rejected, because their shadow would then be too broad.

## The ray-tracing interface

```csharp
public readonly record struct Ray(Vector3 Origin, float MinimumDistance,
                                  Vector3 Direction, float MaximumDistance);   // 32 bytes
public readonly record struct RayHit(float Distance, uint PrimitiveId, float U, float V) { // 16 bytes
    public const uint None = uint.MaxValue;
    public bool IsMiss => PrimitiveId == None;
}

public enum RayQuery { Nearest, AnyHit }

public sealed class RayGeometry {                    // immutable once created
    public ReadOnlyMemory<Vector3> Vertices { get; }
    public ReadOnlyMemory<uint> Indices { get; }     // three per triangle
    public HeightField? Terrain { get; }             // regular grid; a cell can be without data
}

public interface IRayTracer {
    string Name { get; }                             // with version, goes into ProductInfo.Profiles
    ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct);
}

public interface IRayScene : IAsyncDisposable {
    int PreferredBatchSize { get; }
    long SizeBytes { get; }                          // main memory it keeps, without the geometry
    ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits,
                         RayQuery query, CancellationToken ct);
}
```

- **The cut is at batches of rays.** Ray generation, coverage, reflection, accumulation and speckle are written once, in C#, for both versions. The tracer only answers what a ray hits.
- One call per ray would make a graphics card useless; batches of some ten thousand to a million rays suit it. The processor version completes a batch at once, without a task switch.
- **Batches have a greatest size** *B*: the tracer's `PreferredBatchSize`, 32,768 rays for the processor version. A whole block at once would be 2.56 million first rays at 20,000 pixels per line, 123 MB for each block in progress. Instead, each block works through its lines piece by piece:
  1. Trace up to *B* first rays. Pairs that need a ray in between go on a waiting list for their number of halvings, 1 to 6.
  2. Always continue with the list that has the **most** halvings, with at most *B/2* pairs at a time. Start new first rays only when all lists are empty.
  3. Reflections and return paths of the finished intervals follow at once, in batches of at most *B*, before the next step.

  Halving *B/2* pairs gives at most *B* new ones, and their list was empty. So the lists never hold more than 5 · *B/2* + *B* = **3.5 *B*** pairs, however rough the ground is. The result does not depend on *B*, because each pair is decided on its own.
- A ray and its hit take 48 bytes. The 5 km case below moves 48 GB to and from a graphics card on flat ground and 79 GB on steep ground. At an assumed 10 to 25 GB per second that is 2 to 5 and 3 to 8 seconds. **This is the payload only.** Copying through staging memory, waiting for each batch and sending the scene come on top; the trial measured them ([page 65](../65-radar-products-graphics-card-gain.md)).
- **Alternative kept in reserve:** a coarser interface, "render this block", with the whole pipeline on the card. It is faster but doubles the physics in a second language. The trial estimated the gain, and it stays out for now ([page 66](../66-radar-products-sar-gpu-proposal.md#adding-up-on-the-card-not-now)).

**The two versions need not agree bit for bit.** They must pass the same reference tests, and their images of the test block must agree within a tolerance:

- **How the tolerance is set:** before any graphics-card code exists, the processor version makes the test block twice, the second time with all rays shifted by half their spacing along the line, speckle off. The lines themselves do not move, because the card gets the same rays through `IRayTracer`. The difference between the two is what the sampling itself leaves open.
- **The tolerance:** **0.13 dB** for the 99th percentile of the difference per pixel, over the pixels above the noise floor, and **0.001 %** of the pixels for the shadow mask. Measured were 0.124 dB and 0.0003 % ([page 62](../62-radar-products-first-image.md)). If a card exceeds the limit of the mask, those pixels are looked at before anyone raises it.
- **What is compared:** intensity in decibels per pixel above the noise floor, the shadow mask, and the position of the edges of the five recognisable buildings (one pixel).

### Contract

These rules bind every implementation of `IRayTracer`. One set of contract tests checks them, and any tracer can be run through it.

**What a hit refers to**

- `PrimitiveId` counts within **one** scene. 0 to *n* − 1 are the triangles in the order given. After them come the terrain cells row by row, two triangles each: *n + 2 · (row · columns + column)*, plus 0 or 1. **The diagonal** runs from corner (row, column) to corner (row + 1, column + 1). The corners in order are, for triangle 0: (row, column), (row, column + 1), (row + 1, column + 1); for triangle 1: (row, column), (row + 1, column + 1), (row + 1, column).
- The tracer knows no objects and no materials. The caller keeps a table from triangle to object, flat face and surface class. Coverage compares faces through this table, never through numbers of the hardware. The class of a terrain hit comes from the class grid.
- A number means nothing outside its scene. What is stable across the static scene and the vehicle scenes is the **object** in the caller's table: the `FeatureId` of a building, the `Id` of a target. The vehicle scenes of all time steps list the same vehicles in the same order, so there the numbers agree too.

**Rays**

- Coordinates are metres in the scene's `LocalFrame`: east, north, up. `Vertices`, terrain and rays use the same frame.
- The caller supplies directions of length 1, within one part in a million. The tracer does not normalise; `Distance` is therefore in metres.
- A hit counts if *MinimumDistance < distance < MaximumDistance*. **Both limits are exclusive**, because the triangle tests of common graphics-card interfaces are understood to work that way. That is **not verified**; [note 44](../44-radar-products-graphics-card.md) only asks for a clear rule. Slice C1 checks it for the chosen technology. The caller must not rely on a surface exactly at a limit.
- **Reflected and return rays start 4 mm off their surface,** along its normal, on the side the ray came from. That is about twice the step of a `float` between 16 and 32 km from the origin. A larger distance moves the ray past nearby edges; a smaller one lets a surface block its own rays. In a test scene with 60 buildings, 9 of about 12,200 double reflections were lost at 4 mm and 24 counted wrongly, all close to edges (measured by the lead engineer in slice S2).
- Triangles are hit from both sides. Terrain cells without data are not hit.
- Values that are not finite are a fault of the caller. Checked versions of the build throw, the released one does not promise a result.

**Hits**

- `hits[i]` belongs to `rays[i]`. `hits` may be longer than `rays`, and the rest is not touched. If it is shorter, the call throws before it starts.
- **Miss:** `PrimitiveId` is `RayHit.None`, `Distance` is positive infinity, `U` and `V` are 0.
- **`Nearest`:** all fields are valid. `U` and `V` are the weights of the second and third corner, in the order of `Indices` or, for terrain, in the order above.
- **`AnyHit`:** only `IsMiss` is valid. The other fields may hold anything.
- **Ties** in `Nearest`: at exactly equal distances the processor version returns the lower primitive number. Surfaces in the same plane can differ by rounding, so the caller must not rely on which of them is hit. Coverage must therefore give a gap-free result whichever of the two each ray reports. Graphics-card hardware promises no order. A card version may return either surface, and the effect counts within the tolerance above.

**Memory, cancellation, concurrency**

- From the call until the returned task has completed, `rays` and `hits` belong to the tracer. The caller neither reads, writes nor returns them to a pool, **also after asking for cancellation**.
- **Once a call has completed, failed or been cancelled, the tracer never touches that memory again.**
- `PreferredBatchSize` is advice. Any batch size is valid: a tracer with a hard limit of its own splits the batch inside.
- A cancelled call completes only when no thread and no card can touch the memory any more. It then throws `OperationCanceledException`, and the contents of `hits` are undefined. A failed call completes under the same condition, but throws `RayTracerException`.
- Several `TraceAsync` calls may run on one scene at the same time, with separate `hits`. An implementation may work them off one after another.
- `DisposeAsync` refuses new calls with `ObjectDisposedException`, waits for running ones and then frees the scene. It does not cancel them. A second call does nothing.
- `RayGeometry` never changes, and a tracer may keep a reference to it instead of a copy.

**Failure and fall back**

- A tracer that cannot start or continue throws `RayTracerException`. A program fault is not wrapped in it, with one exception: an invalid ray that was not sent to the card, see "Scene and rays" below.
- **Before the image:** without a suitable card (one that is only emulated in software does not count), or if preparing fails, the processor version is used, with the notice `sar.tracer-fallback`. The failed tracer has answered no ray yet, so the image simply goes on with a scene prepared by the processor version.
- **During the image, before `BeginAsync`:** the whole image starts again on the processor, with the same notice. That covers every image returned as a whole, and a streamed one whose sink has not been called yet. `BeginAsync` is called only when the first row is ready, so a file header is never written for an image that then restarts.
  - An image returned as a whole goes through a sink of the library's own. That one may begin a second time; a sink of the application never does.
  - The restart keeps the loaded scene and its triangles. Everything that counts or adds up is made anew: `MaxRays`, vehicles, shadows, filter. The failed tracer's scene is released first, so the two never need memory at the same time. Progress starts again.
- **Only a `RayTracerException` leads to the processor,** and only if the image was not made there already. Cancelling, a limit that is reached and a failing sink never do.
- **The notice contains the message of the exception.** It reaches the application's clients, so a tracer's messages name the reason, but no card, driver or path. Those are in the inner exception and in the tracer's own properties.
- **During a streamed image, after `BeginAsync`:** the image ends with `AbortAsync` and the exception. Continuing on the processor would mix two versions in one image, and rows already sent cannot be taken back. The application can request it again, naming the processor version.
- `SarOptions.FallBackToProcessor` (default: yes) turns the fall back off.
- **`Tracer` in `SarImageHeader` and `SarImage` names the version that made the image,** always, also without a fall back. The library always sets it. It is not a required member, so existing code that builds a header still compiles; there it is null. `ProductInfo.Profiles` keeps the same name as its last entry.
- Header and `ProductInfo` are therefore built when the choice is final: after the scene is prepared, and again after a restart.
- "Identical, bit for bit" holds for `processor/1` on the same machine. For `vulkan/1` it was seen in every repeat of the trial, but it is not promised.

**Two scenes**

- Static scene and vehicles are traced separately, and the nearer hit is chosen above the tracer. At equal distance the static scene wins. For `AnyHit`, a hit in either counts.
- **Scenes of vehicles are always prepared by the processor version,** whichever tracer the application gives. This covers the small scene of each time step and the surroundings of a vehicle from outside. They are small, there are many of them, and preparing each on a card would probably cost more than it saves. Rays of vehicles against the static scene go to the given tracer.
- A combined query may be added later as an interface of its own. Existing tracers stay valid.

Device handles, buffer types and a fixed memory layout are deliberately not part of the contract. The sizes in the comments are for planning.

## The processor version

| Part | Technique | Why |
| --- | --- | --- |
| Buildings, bridges and props | Bounding volume hierarchy, built with binned surface area heuristic ([Wald 2007](https://doi.org/10.1109/RT.2007.4342588)) | The standard method; its paper reports over a million triangles per second on one core of its time |
| Ray and triangle | Watertight test ([Woop, Benthin, Wald 2013](https://jcgt.org/published/0002/01/05/)) | No ray slips between two adjoining triangles. A leak would show as a false bright spot inside a shadow. It needs slightly enlarged boxes in the tree |
| Terrain | Height field with a pyramid of maximum heights ([Tevs, Ihrke, Seidel 2008](https://doi.org/10.1145/1342250.1342279)) | 25 million cells take about 0.17 GB (heights plus a pyramid of minima and maxima). As triangles they would take several GB |
| Speed | Vector instructions from .NET, wider tree nodes | Second step, only if the measured speed calls for it |

- **Precision:** first rays do not start at a radar 100 km away, where a `float` is too coarse, but above the ground, computed in `double`.
- **First rays run through fixed layers.** The layers are 500 m high (start value) and counted from the reference height; the lowest one reaches down to the lowest ground. In each layer the ray starts anew at the layer's upper limit, or at the radar if that is lower, and ends 0.1 m below the layer's lower limit, so that no gap opens. The first layer from above with a hit counts. Layers above the highest place that a line can meet are left out, see "Large areas".
  - Why: the start is rounded to `float`. If it depended on the scene's highest place, a mast or mountain outside the image would move the rays, and at edges some would hit another surface. In a test with two start heights, 1 % of the pixels differed by more than a series allows.
  - The 0.1 m must stay below the 1 m that is added to the highest place when layers are left out. Then whatever a layer can hit is also found when another scene has more layers.
  - A scene that rises less than 500 m above the reference height has one layer and costs nothing extra.
- **Range:** the range of a hit is computed in `double` from the hit point and the radar position.
- **Ties** between two surfaces at exactly the same distance go to the lower primitive number, so the answer does not depend on the shape of the tree. The caller lists triangles in the order of object identities, so which of two objects wins does not depend on the loaded area either.

## The graphics-card version

**Decided on 2026-12-28,** after the trial on [page 65](../65-radar-products-graphics-card-gain.md) and the proposal on [page 66](../66-radar-products-sar-gpu-proposal.md): Vulkan through Silk.NET, in the package `Sar.Gpu`. `Sar` gets no new dependency. The interface above does not change. Not built yet; the names below may still change.

```csharp
public sealed class VulkanRayTracer : IRayTracer, IAsyncDisposable, IDisposable {
    public VulkanRayTracer(VulkanRayTracerOptions? options = null);  // starts the card; does not throw without one
    public string Name { get; }                                      // "vulkan/1"
    public string? DeviceName { get; }                               // model and driver, for the application's log
    public string? UnavailableReason { get; }                        // null while the card can be used
}

public sealed record VulkanRayTracerOptions {
    public string? DeviceName { get; init; }                         // default: the first suitable card, separate ones first
    public long? MaxCardMemoryBytes { get; init; }                   // default: a share of what the driver reports
}
```

- **The application makes the tracer and gives it to `SarImager`.** Without it nothing changes. It keeps one for as long as it runs, for all imagers, and disposes it after them. `SarImager` does not dispose it.
- **Disposing** refuses new scenes and waits until the scenes in use are released, so an image that is still being made is finished first. A second call waits for the same end.
  - It also ends when a card does not answer: every waiting call gives up after the time limit, and once the running calls have ended, all scenes of that card count as released, although their memory is kept (see "A card that fails"). Disposing never waits for the card or its driver without a limit. If a card is just being started, it waits until that start has ended, for which the system has to start threads, and then closes the card. A start whose own thread has not begun yet is given up instead, so disposing never waits for the thread pool.
  - `Dispose` does the same as `DisposeAsync` and blocks its thread meanwhile. It exists because the service container of .NET [throws](https://github.com/dotnet/runtime/issues/43970) when it is disposed synchronously and holds a service that is only `IAsyncDisposable`.
- **Make it when the application starts.** Starting the card took about 0.4 s in the trial.
- **Without a suitable card the constructor does not throw,** so the same program runs on a server without one. Preparing a scene then fails at once with `RayTracerException`, before any work, and the rules above lead to the processor. The application sees the reason in `UnavailableReason`.

### Scene and rays

| Part | How | Why |
| --- | --- | --- |
| Search tree | One tree of the card, built by the driver, with two parts: objects first, then terrain. The simpler, quickly built kind, as in the trial | The part and the number inside it give `PrimitiveId` directly. A new scene comes with every image, so building time counts |
| Terrain | As triangles in that tree, with the diagonal and the order of corners from the contract | One search and very little shader code. A height field in a compute step would be a second search to write and to test. Price: memory on the card, see below |
| Cells without data | Both triangles of the cell collapse to one of its corners: three times the same index. It is a corner that has data, if the cell has one. A corner without data gets a height that occurs in the terrain: height 0 could lie far below and make the boxes of the search tree larger than needed. "Not a number" is never sent | [Vulkan](https://docs.vulkan.org/spec/latest/chapters/accelstructures.html#acceleration-structure-degenerate-prims) never hits such triangles, and their numbers stay. Rejected: a first coordinate that is "not a number". Vulkan allows it, but the software device (Mesa 25.2.8 and 26.2.4) then also loses triangles beside the hole: 586 of 32,768 rays were wrong in a trial, none with collapsed triangles ([page 67](../67-radar-products-software-card.md)) |
| Rays | One compute shader with ray queries | No further stages are needed. The finished shader is a file inside the package, so nobody needs a shader compiler. A test fails if its source was changed without compiling it again |
| Batches of up to 1,024 rays | The processor version answers them. Each scene therefore holds its tree as well | The way to the card costs more than such a batch. It is part of `vulkan/1` |
| Larger batches | Copied to staging memory, split at 32,768 rays, copied back when the card is done | The caller's memory is touched by the processor only. So the contract also holds when a card is lost in the middle of a batch |
| Rays that are not valid, for example "not a number" | Every ray of a larger batch is checked before it goes to the card, in every build: all numbers finite, the least distance not negative, the length of the direction 1 within 2 parts in a million. The contract asks for 1 part; the rest is room for rounding. With a wrong ray that part of the batch is not sent, and the call ends with a `RayTracerException` that has an `ArgumentException` with the values of the ray inside. So the processor makes the image again from the start, and its notice names the reason. The card does not count as failed and can make the next image. In checked builds the image still fails if the processor meets the same invalid ray | Vulkan does not define what a card does with such a ray, and it can be lost. The cost was below 1 % in the measured images, see [page 80](80-testing.md#checks-by-hand-for-c2). The processor version checks in checked builds only |

- **Memory of the process:** at most as many batches travel at once as the processor has threads; further calls wait. Each needs 1.5 MB of staging memory, and sending a scene 16 MB: 46 MB with 20 threads. This belongs to the tracer, not to an image, and stays the same however many images are made. So `SizeBytes` contains the processor's tree only, and `MaxMemoryBytes` does not contain the staging memory; the guide names it. Counted for each image, it would be counted several times, and an image just below the limit would be refused with the card and made without it.
- **Watertight:** Vulkan [says "should", not "must"](https://docs.vulkan.org/spec/latest/chapters/raytraversal.html#ray-traversal-watertight), but expects and tests it. The contract tests check it on the card.
- **Limits of a ray** are to be exclusive, see "Rays" above. C1 checks it.

### Memory of the card

One tracer keeps **one account** for all its images. Without it, four images that look at the same moment would see the same free memory and together take too much.

- **The limit** is 80 % (start value) of what the driver reports as [usable by this process](https://docs.vulkan.org/refpages/latest/refpages/source/VkPhysicalDeviceMemoryBudgetPropertiesEXT.html), or `MaxCardMemoryBytes` if that is less. It is read again at every check. Without the Vulkan extension for it: half of the card's memory (start value).
- **Reserve, then send.** The driver names the size of a tree before it is built, and for each buffer how much memory it really needs. Checking and reserving are one step under a lock, and the reservation is for the greatest need, which is while the tree is built. The processor's tree is built only after that, so a refusal costs almost nothing.
- **One scene at a time is sent and built.** Afterwards the reservation shrinks to what stays. The sent triangles are released then too: Vulkan allows it, because a finished tree is complete in itself. The trial kept them.
- **It is given back when the scene is released,** in every case: finished, failed or cancelled.
- **What a failed card still holds counts against the limit of the next one.** For a card that does not answer that is for ever. The driver's figure for the process should contain it, but is an estimate; so at least the amount that the tracer knows is taken off.
- **What the tracer needs for itself is taken off the limit,** about 1.5 MB for each batch that can travel at once. It is taken at the start, so a `MaxCardMemoryBytes` below it does not prevent it; then no scene has room, and the processor makes every image.
- A tree above the driver's limits for one block of memory or for the number of triangles counts as too large.

| Case | What happens |
| --- | --- |
| Need above the limit, even if this tracer held nothing else | The processor makes the image at once |
| Fits, but other images of this tracer hold the memory | Waits in the order of arrival and can be cancelled. After 10 s (start value) the processor makes it, otherwise a slow receiver of a streamed image could hold up all others |
| Another program takes memory while an image waits | The next check sees it, because the limit is read again |
| The driver refuses in spite of the check | The processor makes the image |
| The driver moves memory out of the card instead | The image is right but slow. The tracer does not notice |

Images cannot wait for each other in a circle: each reserves once, before its first ray, and vehicles need nothing from this account. A second tracer or a second process counts as another program.

### A card that fails

- **Failed:** the driver reports the card as lost, the card or its driver has not answered for 10 s (start value), or an answer was incomplete. Every call on every scene of that card then throws `RayTracerException`, and each image follows the rules under "Failure and fall back".
- **The 10 s hold for every call of the driver, not only for the wait for an answer.** Nothing can interrupt a thread that is inside the driver, so no image waits on such a thread:
  - Every call of the driver is made by threads that belong to the card. The image waits for their answer, up to the limit.
  - **The time counts from the moment in which a thread has begun the work.** Before that nobody has asked the driver, so a wait for a thread never counts against the card. Counted from the order, as at first, healthy simulated cards were given up on a busy build server, which needed up to 2.9 s to start a thread.
  - **The drawback:** if the system starts a thread late, the image waits for it without a limit of ours. It can be cancelled meanwhile and then ends at once.
  - **On a very busy PC a slow start can count as one silence,** and a second one switches the card off for that tracer. If the last attempt does not get through its start, `UnavailableReason` says that with the reason, and not only that a card failed. If no card has ever started, it says that no suitable one was found.
  - Each thread notes its next call and the time before it makes it. A watch with a thread of its own looks at these notes, 20 times within the limit but at least every 0.5 s, and gives the card up when one is older than the limit. So a call that hangs is noticed up to 0.5 s late, and one that comes back within that time counts as answered. The notes also name the call that hangs.
  - A card that was given up is not used, released or closed by anybody else. If the call does come back, its thread makes no further one. A batch that was still answered is not used either.
  - If a release fails, the card is given up as well. What is left then counts against the memory of the next card.
  - The caller's rays and hits are lent for the length of the wait. After that no thread of the card touches them.
  - Rejected: a longer limit in the tests only, because it would hide that a healthy card can be given up.
  - Rejected: calling the driver on the image's thread, as before. The limit then held only for the wait for an answer, and an image hung for 300 s in a trial. Rejected as well: threads of the pool, because each hang would take one from the application for ever.
- **A helper thread for each card starts the other threads.** In .NET the one that starts a thread is held up until the new one runs. Neither an image, which could not be cancelled meanwhile, nor anybody who holds a lock may wait for that.
  - Work goes into a queue. A thread of the card that is free takes it at once, without the helper. Only if there are too few does the helper start another one.
  - **Each piece of work is begun or cancelled, never both.** One atomic step decides. Work that was cancelled before a thread took it makes no call of the driver and does not touch the caller's memory. The cancellation then takes it out of the queue as well, so it does not keep that memory until a thread is free.
  - When the card has failed, work that has not begun ends at once with the same error, and is not counted as a further failure. Only the releases of a lost card, and its closing, are still done.
  - **No code of the application runs on these threads,** except that of its own memory for rays and hits. The execution context of .NET is not passed on, because entering and leaving it can call the application.
  - **If the system refuses a thread,** that piece of work ends with `RayTracerException`, and the processor makes the image. The card goes on, and nothing is counted against it, also if it was about to be started. The helper goes on too. Releasing a scene and closing the card are not refused but wait for a thread that becomes free, because otherwise the memory would stay taken.
  - **The end:** closing the card is a piece of work like the others. After it, or when it is given up, the helper and all threads that do not hang end. Of a card that does not answer nothing is released, so closing it needs no thread. A card that still answers has a thread that comes back and closes it. So disposing the tracer waits for the system to start a thread only if the start of a card has already begun at that moment. All these threads are background threads, so they do not keep the process alive.
  - **The start of a new card after a failure has a thread of its own,** which ends with the start. A thread of the pool only starts that one. Before, a thread of the pool waited for the whole start: with 32 tracers whose new cards started slowly at once, the pool grew from 4 to 32 threads, and other work waited up to 2.3 s for it (measured on 2026-12-29 on build servers).
    - Each tracer starts one card at a time, however many images ask. They all wait for the same start.
    - An image that waits for it can be cancelled and ends at once. The start goes on: the card is there for the next image, or is closed with the tracer.
    - **Whoever waits also looks for itself, about once a second.** The result is noted before anybody is told. If the system refuses a thread at that very moment, .NET leaves out the images that come later in its list; they find the result by looking. The same holds for the wait until the old card is no longer used. Without a thread for longer, they go on when there is one again. Rejected: telling each image separately until it succeeds, because that depends on what .NET does inside.
    - If the system refuses the thread, every image that still waits gets the error that leads to the processor. Nothing is counted against the card, and the next image tries again.
    - **Each start is taken once:** by its thread, by the refusal or by the end of the tracer. One atomic step decides it. A thread that comes too late does nothing.
  - **What remains:** until the system has started that thread, one thread of the pool is held. And if the pool has to start a thread of its own first, the image that asks waits for that and cannot be cancelled meanwhile. .NET does the same for every other piece of work that is handed to the pool. An application that limits its pool and lets all threads of it wait for images stops itself, here as everywhere in .NET.
  - Rejected: letting the pool start the threads, because the application may keep it busy. Rejected as well: starting all threads beforehand, because their number depends on how many images run at once.
- **What belongs to a lost card is still released.** Vulkan [requires and allows it](https://docs.vulkan.org/spec/latest/chapters/devsandqueues.html#devsandqueues-lost-device). It happens when the last scene on it is released, on a thread of the card and outside the tracer's lock: a driver that hangs there holds up the end of the tracer up to the limit, but no image.
- **A card that does not answer and is not reported as lost** may still write to its staging memory. That memory and the card's objects are then never released, because releasing them could end the process. After the second time the tracer makes no further attempt. More than two are possible only if the application keeps scenes of several lost cards, and those cards hang together when they are closed.
- **An incomplete answer** (decided on 2026-12-31). In a trial the driver reported a batch as done whose answer was not there ([page 80](80-testing.md#checks-by-hand-for-c2)). So every batch proves its answer:
  - **How:** each batch has a number, which goes to the card with the commands and once more behind the rays. The first ray of each group of 64 writes both behind the hits. The last word behind the rays is a mark that is not a number, because otherwise old rays in that place could look like the number; no valid ray holds such a value. The mark also counts how often the numbers have begun again. All cards share one count, because a new card can get memory that still holds the answers of an earlier one. An application that loads the library twice has two counts, so each begins at a random number out of 2^53. That both give the same numbers is then possible but very unlikely. Before the batch, the memory for the answer is filled with a value that no hit has. The processor looks at all of it before a hit reaches the image.
  - **It notices** an answer that is missing as a whole or in part, one left over from an earlier batch, groups that were not computed, and rays whose end did not arrive. What it cannot see is on page 80.
  - **The card is given up at once,** like one that does not answer: no second look, no further batches, and nothing of it is used again or released, because it may still write there. It counts like a missing answer, so after the second one the tracer makes no further attempt. The notice says "The graphics card gave an incomplete answer."
  - If the card has been reported as lost in the meantime, it counts as lost and not as this.
  - Rejected: looking again a little later. In the trial that did not help, and a driver that reports the end too early once cannot be trusted with the next batch.
- **An address that does not fit.** Vulkan wants the corners and indices at a multiple of 4, but does not say outright that a driver always gives such an address. If one does not, the scene is refused before anything is sent, and the processor makes the image. The card is not counted as failed.
- **The next image makes a new attempt** with a new device, but only when every call on the old one has ended. Until then a card that was reported as lost can still turn out not to answer, and the two are counted differently; so a failure is counted, and the end of all attempts decided, only then. Those calls end within the 10 s, or when the processor has finished a tree that it is building; an image that waits for this can be cancelled. Scenes of the old card that are merely not released yet hold up nobody. When the tracer stops trying:

  | Loss | The tracer stays on the processor |
  | --- | --- |
  | Reported by the driver | After two losses without a finished image between them. A finished image clears the count, because a backend runs for months and a driver update can count as a loss |
  | The card does not answer, or its answer is incomplete | After two in total, both kinds together. A finished image does not clear this count, because the memory is never released |

  - The tracer knows scenes, not images. "Finished" means: a scene on the new device was released, the card had answered at least one batch for it, and none of its calls failed or was cancelled.
  - Several images that lose the same device count as one loss.
  - Once it stays on the processor, `UnavailableReason` says so, until the application makes a new tracer.
- **Cancelling** takes effect before a batch, between the parts of a scene that is sent, and while waiting for memory, for a turn or for a thread. What the card has already begun goes on without the image, and its memory stays reserved until it has ended. At its end an image waits 100 ms (start value) at most for its scene to be released.

### Neighbouring images

The strict promise of a series holds for `processor/1` only, see [page 53](53-sar-area-and-neighbours.md#series-and-graphics-card).

## Large areas

### Rays and time

Planning figures: 4 first rays per pixel, on flat ground 2.5 rays in total per first ray (1 first ray, an assumed 0.15 at object edges, the rest for reflections and return paths), and the measured speed on all cores of one desktop processor.

**Measured on 2026-12-22**, in million rays per second (Intel Core i7-12700K, 12 cores, 20 threads, Windows 11, .NET 10.0.11; artificial town on 1 m terrain; the lower of two runs):

| Scene | Cores | First rays | Reflected | Back to the radar |
| --- | --- | --- | --- | --- |
| 1 x 1 km, 48,510 triangles | One | 3.25 | 2.78 | 4.08 |
| | All | 29.7 | 25.6 | 38.8 |
| 5 x 5 km, 857,682 triangles | One | 2.83 | 2.43 | 3.47 |
| | All | 25.4 | 22.5 | 32.3 |

- These figures come from slice S4 and replace those of S2. The tracer had a fault that made it about 45 times slower on this processor's efficiency cores; without it, all cores together are 11 to 16 % faster than measured then.
- **The kind of core matters.** On 1 x 1 km (one run each), the 8 performance cores alone reach 27.5, 25.7 and 37.8, nearly as much as all cores; the 4 efficiency cores alone 7.1, 6.1 and 8.4. So do not multiply the figure for one core by the number of cores.
- Preparing the scene takes 0.04 s for 1 x 1 km and about 1 s for 5 x 5 km.
- Speed on Linux was not measured. The design had assumed 1 million rays per second and core.

**Whole images at full speed, measured on 2026-12-22** on the merged slice S4 (same machine, power throttling switched off, 19 threads unless stated, 0.5 m pixels, artificial town with 2 to 3 ground patches per building; no reflections yet; without loading real terrain). Where there are several images, the first of the process is left out:

| Area | Time | Images | Rays | Peak memory of the process |
| --- | --- | --- | --- | --- |
| 1 x 1 km | 0.98 to 1.25 s | 11 | 21.4 million | 309 to 386 MB |
| 1 x 1 km, 8 threads | 1.35 to 1.64 s | 3 | 21.4 million | 210 MB |
| 1 x 1 km, 1 thread | 9.3 s | 1 | 21.4 million | 120 MB |
| 2.5 x 2.5 km | 6.2 to 6.3 s | 2 | 118 million | 470 MB |
| 5 x 5 km | 23.6 s; first image 24.9 and 25.1 s | 1 and 2 | 453 million | 1,249 to 1,290 MB |
| 5 x 5 km, picture turned by 30° | 27.5 s, a first image | 1 | 462 million | 1,676 MB |

- **Grid of ground materials:** 4.3 MB and 0.03 to 0.09 s to build for 1 x 1 km, 88 MB and 0.9 to 1.1 s for 5 x 5 km. One value per cell would take 5.0 and 104 MB, so with this many small patches the grid saves only about 15 %. Building it allocated 930 MB in passing for 5 x 5 km. Since slice L1 all squares share their lists: with 62,500 made-up patches on 5 x 5 km it is 233 instead of 1,051 MB, in 1.9 instead of 2.7 s (one run each, with the copy of the patches in the scene). One question takes 15 to 18 ns. With patches, a 1 x 1 km image takes 0.10 s longer on average (1.14 instead of 1.04 s), and 0.01 s of that is tracing.
- **A turned picture** of 1 x 1 km takes 17 % longer at 30° and 19 % at 45°, with 9 % more rays.
- **A mast costs almost nothing, in the image or outside it,** since slice L1 gives every image line its own greatest height. Before, one height held for the whole scene: every line aimed far enough behind the image to find a top of that height there, and traced each ray once per 500 m layer.
  - **How:** a first ray stays in the plane of its line, so only what crosses that plane can be hit. The layers and the reach behind the image follow from the greatest height there. The starting points stay fixed, so no pixel changes. Reflected rays leave the plane and are not covered by it.
  - **The height is an upper bound.** Every triangle counts with its highest corner for all lines it touches and one more on each side. Terrain corners are collected in strips along the path, at least one cell wide, and a line takes all strips that a cell crossing it can touch.
  - **Measured on 2026-12-23,** artificial town, 1 x 1 km, 0.5 m pixels, 19 threads, with double reflections; the mast is 6 m wide. The check value over all pixel values is the same before and after in each row, and with the mast outside it is that of the image without a mast:

    | Scene | Million rays before | after | Tracing before | after |
    | --- | --- | --- | --- | --- |
    | No mast | 30.5 | 29.4 | 8.3 s | 7.7 s |
    | Mast of 600 m in the image | 150.2 | 31.0 | 14.0 s | 8.8 s |
    | 600 m, outside | 150.0 | 30.1 | 13.1 s | 8.9 s |
    | 1,200 m, outside (first image) | 469.7 | 30.1 | 26.9 s | 11.2 s |
    | Turned by 25° | 34.4 | 32.5 | 8.9 s | 8.8 s |
    | Turned by 25°, 600 m in the image | 185.9 | 33.6 | 17.1 s | 9.8 s |

  - **Compare these times only with each other.** The runs had a lower priority than other programs, which makes them several times slower than the other tables on this page. Unless stated, it is the second image of a process, one run each.
  - The test block of milestone M2 has the same pixels as before and takes the same time within the spread of the runs. It has no high tops.
- **The corrections after the first review,** among them the wider test against boxes, cost about 4 % of the tracing time (0.89 instead of 0.86 s; single images spread by 6 to 10 %).

**The finished image, with double reflections, resolution and speckle, measured on 2026-12-22** in slice S5 at `76aacda` (same machine and settings, ground patches, 0.5 m pixels, 19 threads, usual limits, each time the first image of a process):

| 5 x 5 km | Time | Rays | Peak memory of the process |
| --- | --- | --- | --- |
| Straight, to a sink | 37.8 s | 611 million | 834 MB |
| Turned by 30°, to a sink | 40.5 s | 632 million | 1,783 MB |
| Turned by 30°, returned in memory | 111.6 s | 632 million | 2,112 MB |

- 1 x 1 km takes 1.6 to 1.9 s after the first image (at `fea8124`). Resolution and speckle add no time that can be measured: without them 5 x 5 km took 37.0 to 38.6 s, turned 39.7 to 41.1 s.
- **A turned picture returned in memory took so long because it was held twice,** 0.5 GB each. By calculation that left room for only a few of the 19 threads below `MaxMemoryBytes`. Since slice L1 the result takes the place of the picture.

**Large images after slice L1, measured on 2026-12-23** (5 x 5 km, 0.5 m, 19 threads, artificial town without ground patches, one run each). The runs had a lower priority than other programs, so compare these times only with each other. The check values over all pixels are the same before and after:

| 5 x 5 km | Time before | after | Peak memory of the process before | after |
| --- | --- | --- | --- | --- |
| Straight, to a sink | 194 s | 200 s | 802 MB | 794 MB |
| Straight, to `PngWriter` | not measured | 204 s | not measured | 819 MB |
| Turned by 25°, to a sink | not measured | 188 s | not measured | 1,450 MB |
| Turned by 25°, returned in memory | 211 s | 211 s | 1,846 MB | 1,429 MB |

- **The turned picture in memory did not get faster here.** The gain in time that the table above suggests has not been shown.
- **Cancelled within 81 ms** at worst, in 48 images of 5 x 5 km given up after 0.25 to 6 s, half of them turned. That covers loading, building and the start of the tracing.
- **Large arrays are kept and used again.** The filter first created its arrays anew in every call, by calculation 1.1 GB over the turned picture. .NET clears such arrays late, and the peak was 2,711 and 2,729 MB.

**With double reflections, measured on 2026-12-22** in slice S5 (same machine and settings, 1 x 1 km, no ground patches; the first image of the process left out, both versions one after the other):

| | Without | With |
| --- | --- | --- |
| 19 threads | 1.05 to 1.16 s | 1.71 to 1.85 s |
| 1 thread (one image) | 9.8 s | 16.9 s |
| Rays | 21.4 million | 30.4 million |
| Greatest working set, 19 threads | 368 MB | 465 MB |

A tenth more lines are traced beside the image; at 5 x 5 km that share is 2 percent.

**Whole images before that, mostly slowed down by Windows, measured on 2026-12-22** (same machine, artificial town, delivered to a sink, without the first image of a process; no reflections yet, which slice S5 adds; without loading real terrain):

| Area | Pixel | Cores | Time | Rays per pixel | Peak memory of the process |
| --- | --- | --- | --- | --- | --- |
| 1 x 1 km | 0.5 m | 8 performance cores, 16 threads | 0.97 to 1.13 s | 5.3 | 330 MB |
| 1 x 1 km | 0.5 m | 1 performance core, 1 thread | 8.8 s | 5.3 | 99 MB |
| 1 x 1 km | 1 m | Chosen by Windows | 1.4 to 1.6 s | 5.6 | 291 MB |
| 1 x 1 km | 0.5 m | Chosen by Windows | 4.3 to 5.1 s | 5.3 | 367 MB |
| 1 x 1 km | 0.25 m | Chosen by Windows | 17.1 to 17.9 s | 5.2 | 287 MB |
| 2 x 2 km | 0.5 m | Chosen by Windows | 19.8 to 19.9 s | 4.8 | 326 MB |
| 5 x 5 km | 0.5 m | Chosen by Windows | 131 to 149 s | 4.5 | 1,118 MB |

- **Where Windows chose the cores, the images ran only as fast as on the 4 efficiency cores alone,** about 4 times slower than possible. The cause is Windows' power throttling of a process without a visible window (measured on 2026-12-22, 1 x 1 km at 0.5 m, 19 threads). Without a window or with a minimised one: 3.9 to 7.4 s, also at normal priority. With a visible window, or without one but with throttling switched off for the process or a priority above normal: 0.83 to 0.93 s. With a visible window and throttling switched on: 5.2 to 5.6 s. A real Windows service was not tested. See [70-backend-use.md](70-backend-use.md).
- The first image of a process took 1.64 s instead of about 1 s.

The times below are **calculated** from the slowest kind of ray on all cores: 25.6 million per second for 1 x 1 km, 22.5 million for 5 x 5 km. They cover tracing only, for the planned number of rays with reflections:

Sloping ground adds rays by halving. The factor below is the mean over slopes with a normal distribution around level ground, measured in the viewing direction. Reflections are assumed to grow with it, which is on the high side.

| Ground (standard deviation of the slope) | Beam 16.7° below horizontal | Beam 10° | Beam 30° |
| --- | --- | --- | --- |
| Flat | 1 | 1 | 1 |
| Rolling (5°) | 1.08 | 1.47 | 1.00 |
| Steep (10°) | 1.65 | 1.78 | 1.15 |

| Area at 0.5 m | Ground | Rays, 16.7° | Time, 16.7° | Time, 10° |
| --- | --- | --- | --- | --- |
| 1 x 1 km | Flat | 40 million | 1.6 s | 1.6 s |
| | Rolling | 43 million | 1.7 s | 2.3 s |
| | Steep | 66 million | 2.6 s | 2.8 s |
| 5 x 5 km | Flat | 1,000 million | 44 s | 44 s |
| | Rolling | 1,080 million | 48 s | 65 s |
| | Steep | 1,650 million | 73 s | 79 s |

- These are means. A whole area on one slope falling away at 14 degrees takes 4 times the rays of flat ground, at 16 degrees 16 times (beam at 16.7 degrees).
- Cost grows with the pixel count: half the pixel size costs four times as much.
- With a limit of half a pixel, which is exactly the flat spacing, every slope falling away would be halved: 1.5 times the rays even on gentle terrain, and 8 times at 14 degrees. That is why the limit is one pixel.

### Expected and greatest cost

- `Estimate` gives the **expected** number of rays without reading data, for flat ground. After the scene is loaded, the estimate is repeated with its real slopes, before the first ray. If it is above the limit, the request is refused then.
- **The greatest possible cost** is far higher: 64 parts per first pair, each with a reflection and a return path. A limit on it would refuse nearly every request. So the number is not predicted but **counted**: when an image has used `MaxRays` (default: 4 times the repeated estimate, times the layers below), it stops with `RequestTooLargeException`, naming the finished share.
- **Layers count in the default limit only.** A ray is traced and counted once for each 500 m layer until it hits, so a deck at 4,000 m costs nine rays for each one that misses it. The default limit is multiplied by the mean number of layers over all first rays, from the greatest height of each line. That is an upper bound, because a ray that hits early needs fewer. For the same reason `Estimate` and the check before tracing leave the layers out: they give the expected cost, and with the bound they would refuse images that keep to `MaxRays`.
- **How the estimate is made** (built in slice L1): the number of first rays is known exactly. It is multiplied by 1.7 for edges, reflections and return paths (start value, 1.65 measured on the artificial town). With the scene, up to 250,000 places of its terrain add the halvings that their slopes cause. That takes about 10 ms.
- **How good it is,** in million rays, 1 x 1 km at 0.5 m:

    | Scene | On level ground | With its slopes | Used |
    | --- | --- | --- | --- |
    | Artificial town | 30.1 | not noted | 29.4 |
    | Artificial town, turned by 25° | 31.2 | not noted | 32.5 |
    | Test block of milestone M2 | 30.1 | 33.0 | 24.5 |

  **Not measured:** a real place in steep mountains. On made-up even slopes the factor lies within 0.7 to 1.4 times the counted one.
- **Without `MaxRays` nothing is refused by an estimate,** only stopped by the count. With it, the estimate for level ground already refuses before the scene is loaded.
- A refusal by the estimate names a pixel size that fits. A stop by the count names none, because the need is not known then.
- Memory has no such spread. Blocks, batches and waiting lists have a fixed greatest size, and scene and tree are measured before tracing starts, so `MaxMemoryBytes` is checked against real sizes. What is counted:
  - Everything that is kept while the rays are traced. What building the mesh and the tree needs for a moment is not part of it.
  - **The count lies above the real use,** because it takes every waiting list as full. Measured on level ground: 86 MB counted and 61 MB used (1.5 x 1.5 km, 1 thread), 160 and 130 MB (the same, turned), about 915 and 601 MB (5 x 5 km, 19 threads). The counts here are calculated from the estimate, the measured scene and the size of a block.
  - **The count must never be below the real use** (decided on 2026-12-23; before, it had to be within 25 percent). A limit that is too low would let the process run out of memory, while one that is too high only traces with fewer threads or refuses a little early. A closer count would need a guess about the slopes.
  - **An automatic test checks it** (`MemoryCountTests`) with 25 buildings on a small image and one thread. It allows exactly the counted 30.0 MB and looks at the memory really in use, in a process of its own: 14.2 MB on level ground, 14.8 MB on rough ground that falls nearly as fast as the beam, and 28.2 MB on the same ground when hits are also shifted so that most neighbours do not agree. Only the last case fills the waiting lists; steep ground alone hardly does. The start value is taken again after the image; if it has fallen, the test says that it cannot be trusted. The test leaves out reflections that land far away, which have their own limit (below).
  - **The limit counts what is kept, so the process can need more for a time:** .NET does not clear memory at once. Measured with the usual 2,000 MB before slice L1: 2,112 MB for the turned 5 x 5 km picture returned in memory, 6 % more. Whoever has little memory should leave room for that.
  - **Too many cores are no reason to refuse.** Every block in progress takes about 18 MB for its rays, so fewer blocks run at once if the memory is short. The image stays the same.
  - A refusal names a pixel size that keeps to all limits, as far as the scene is known then. **With a tight limit there can be two refusals, not more.** The first comes before anything is loaded. How many buildings and how much terrain there are is known only from the scene, and no safe upper bound exists without it. The second counts the loaded scene and the greatest possible size of the tree, so the size it names passes. With another tracer than the built-in one, that tree size is an estimate.
  - Contributions that land far away are kept in a list. It may use what the rest leaves; beyond that the image is refused.

### Memory

With margins of 200 m towards the radar and 100 m on the other sides (assumed), 8 blocks of 64 lines in progress, terrain at 1 m, and the test place's 741 buildings per square kilometre at an assumed 40 triangles of 100 bytes:

| | 1 x 1 km, 0.5 m | 5 x 5 km, 0.5 m | 5 x 5 km, 0.25 m |
| --- | --- | --- | --- |
| Result, 32 bit | 16 MB | 400 MB | 1,600 MB |
| Mask | 4 MB | 100 MB | 400 MB |
| Blocks in progress | 8 MB | 41 MB | 82 MB |
| Rays, hits and waiting lists | 168 MB | 168 MB | 168 MB |
| Surface classes, with margins, at most | 6 MB | 110 MB | 441 MB |
| Terrain and its pyramid, with margins | 11 MB | 193 MB | 193 MB |
| Buildings, with margins | 5 MB | 82 MB | 82 MB |
| **Total** | **218 MB** | **1,094 MB** | **2,965 MB** |
| **Total when streamed** (no result, no mask) | **198 MB** | **594 MB** | **965 MB** |

What follows from it:

- **Rays, hits and waiting lists** take 633 bytes x *B* for each block in progress, whatever the size of the image. The first rays take 545 of them, calculated from the types in the code: 113 for the batch itself (rays, hits, angles and the part that goes on into lower layers), and six waiting lists that each grow to *B* pairs of 72 bytes and keep that size. Reflections and return paths take the other 88. With *B* = 32,768 the first rays take 17.9 MB, all together 20.7 MB, for 8 blocks 166 MB. A graphics card that asked for a million rays per batch would need about 640 MB for each block, so fewer blocks would run at once. The card's version therefore keeps 32,768.
- **Blocks:** the image is worked on in blocks of consecutive lines (start value 64). Only blocks in progress hold 64-bit sums: at 20,000 pixels per line, about 10 MB each.
- **Reflections across block borders:** a double reflection can land some lines away. It lands in the middle between its two surfaces, so at most half their greatest distance away: 50 m, 100 rows of 0.5 m. Such contributions wait in a list until their row is handed over. As many rows are traced before and after the image, so that nothing is missing at its edges. A line is finished when every block within the greatest possible shift is done, plus the few lines that the resolution filter needs. With integer sums the order does not matter.
- **Streaming:** finished lines go to an `ISarImageSink` in order, so an image never has to fit in memory as a whole. The exception is a turned image (see [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md)).
- **Larger still:** because a line only sees a strip of the scene, the scene can be loaded strip by strip. The structure allows this; the first version does not include it and refuses such areas through its limits.
- **Cancellation** is checked between ray batches, also while the scene is loaded and the tree is built. Target: work stops within 250 ms. One batch of 32,768 rays takes at most about 13 ms on one core at the measured speed, so there is ample room for slower machines.

## Public API

```csharp
public sealed class SarImager {
    public SarImager(ISceneSource scenes, IPlatformSource? platforms = null, SarOptions? options = null,
                     IRayTracer? tracer = null, ITargetSource? targets = null);

    // where and when: one of three
    public Task<Resolved<SarArea>> ResolveAsync(SarInputs inputs, PlatformState radar, CancellationToken ct = default);
    public Task<Resolved<SarArea>> ResolveAsync(SarInputs inputs, string platformId,
        DateTimeOffset? time = null, CancellationToken ct = default);
    public Task<Resolved<SarArea>> ResolveAsync(SarInputs inputs, SarSeries series, CancellationToken ct = default);

    public SarEstimate Estimate(SarRequest request);     // pixels, expected rays, memory; no data access
    public Task<SarImage> RenderAsync(SarRequest request,
        IProgress<SarProgress>? progress = null, CancellationToken ct = default);
    public Task<ProductInfo> RenderAsync(SarRequest request, ISarImageSink sink,
        IProgress<SarProgress>? progress = null, CancellationToken ct = default);
}

public sealed record SarRequest {                        // how the image is made
    public required SarArea Area { get; init; }
    public required double PixelSpacingMetres { get; init; }
    public double? ResolutionMetres { get; init; }       // default 1.5 x pixel spacing
    public int Looks { get; init; } = 4;
    public RangeProjection Projection { get; init; } = RangeProjection.Ground;
    public double? ExposureSeconds { get; init; }        // default: from resolution, page 57
    public ulong MeasurementSeed { get; init; }
}

public interface ISarImageSink {
    ValueTask BeginAsync(SarImageHeader header, CancellationToken ct);   // size, placement, grid, credits, notices so far
    ValueTask WriteRowsAsync(int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct);
    ValueTask CompleteAsync(ProductInfo info, CancellationToken ct);     // final counts and notices
    ValueTask AbortAsync(Exception reason);                              // the image is broken off, see below
}
```

- **`targets` comes last,** because `0.1.0` does not have it: calls written for `0.1.0` keep compiling, also those that give their arguments by position.
- **Place, time and series live in `SarArea` only.** `SarArea` keeps the `PlatformState` with its time, and the `SarSeries`. The request cannot give a second time or series, so an image never mixes two moments.
- `ResolveAsync` exists because slant range leads to a place only with the ground height there, and because it chooses the terrain source for the area. It asks `ISceneSource` for terrain only. How it works is on [55-sar-image-formation.md](55-sar-image-formation.md).
- **Order of the calls to a sink:** `BeginAsync` once, directly before the first row; then the rows; then `CompleteAsync` once. The calls never overlap. If the image ends before `BeginAsync`, the sink gets no call at all, only the caller gets the exception.
- **If anything goes wrong after `BeginAsync` was called,** `AbortAsync` is called exactly once, after the running call has completed: when the tracer fails, a limit is reached, the request is cancelled, or the sink itself throws, also in `BeginAsync` or `CompleteAsync`. It has no cancellation token, because it must also run after a cancellation. The caller gets the first exception; one thrown by `AbortAsync` is only logged. A failing sink never causes a restart.
- **Row memory** is valid until the task returned by `WriteRowsAsync` has completed. After that the library uses it again, so a sink copies what it wants to keep.
- The sink knows size, placement and credits before the first row, so a file can carry its credits from the start. Rows come in order and without gaps.
- `SarImage` holds the pixels, the `ProductInfo` with credits, a `SarPlacement` with exact corners and orientation, and an `ImageGrid` that converts between pixels and geographic positions.
- For a polygon, the image is the smallest rectangle around it in the given or default orientation. A mask marks the pixels outside it.

## Rejected alternatives

| Alternative | Reason |
| --- | --- |
| Simulating raw signals and focusing them | Highest realism and very high cost; the required realism does not need it |
| Drawing triangles per line instead of tracing the first hit | Fast, but gives no reflections between surfaces. May later speed up the first hit |
| Floating-point sums merged in a fixed order | Repeatable too, but forces threads to wait and depends on the block size |
| Terrain as triangles in the processor version | Memory, see above. On the card it is done this way |
| Shared geometry for repeated objects such as trees | Saves memory at the price of a second tree level. Add it if props dominate memory in the measurement |

## Open until measured

The time and memory of an image with reflections (after slice S5) and with real terrain and buildings (after S8). The size limits on [70-backend-use.md](70-backend-use.md) are settled with slice L1; a 5 x 5 km image with real terrain and buildings is not measured. The default pixel spacing is 0.5 m; 1 m serves as a quick preview with about a quarter of the rays.
