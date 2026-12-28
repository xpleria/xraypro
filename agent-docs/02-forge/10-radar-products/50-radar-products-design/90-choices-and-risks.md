# Choices, risks and open points

classification: [ATTN-PUBLIC]

- **Scope:** Which choices are decided, what was rejected, what could go wrong, and what is still open?
- **Keywords:** decided choices, rejected alternatives, risks, open questions, recommendations
- **Status:** forge: active
- **Updated:** 2026-12-28
- **Sources:** the other pages of this design; decisions of the owner's representative of 2026-12-22

## Decided

Decided on 2026-12-22, before approval of the design as a whole.

| No. | Question | Decision | Page |
| --- | --- | --- | --- |
| Q-1 | Who flies the radar aircraft? | Both: positions supplied by the application, or built-in patterns | [40](40-simulation.md) |
| Q-2 | How long is a SAR area along the flight path? | As long as the swath is wide, with an optional input to change it | [20](20-shared-types.md) |
| Q-3 | From where does a direction count? | No default. The caller states true north or aircraft nose; a request without it is refused. The demo uses true north | [20](20-shared-types.md) |
| Q-4 | What if only a surface model exists? | Estimate the ground, add the buildings, mark the result. The other policies stay selectable | [30](30-data-sources.md) |
| Q-5 | Moving vehicles in SAR images? | Required before the project counts as finished, as the same vehicles as in MTI, displaced or smeared by their motion. The first images show parked cars only | [57](57-sar-moving-vehicles.md) |
| Q-6 | Slant range and swath width | Distance to the centre of the swath; width measured on the ground | [55](55-sar-image-formation.md) |
| Q-7 | Inputs of a scan | Sector angle is the opening of the whole sector, sector beam width the width of the single beam, and the centre direction a separate, required input | [20](20-shared-types.md) |
| Q-8 | Order of the height rule | Tag, then floor count, then type and footprint | [35](35-height-and-terrain-rules.md) |
| Q-9 | How is a SAR area placed? | By a point as the image centre with a swath width, by slant range with swath width, or by a polygon. If point and slant range are both given, the point wins and the difference is reported | [53](53-sar-area-and-neighbours.md) |
| Q-10 | Orientation of a SAR image | Optional in the request; exact corners and orientation are in every result | [53](53-sar-area-and-neighbours.md) |
| Q-11 | Neighbouring images | Show the same buildings, estimated heights, trees and parked cars, in any order of requests. Imaging a line is the application's task | [53](53-sar-area-and-neighbours.md) |
| Q-12 | What is version `0.1.0`, and when is the project finished? | `0.1.0`: all modules without a graphics card, demo program, documentation. Finished: `0.1.0`, then moving vehicles in SAR, then the graphics-card version | [85](85-build-order.md) |

## Decided with the design

Decided with the approval of the design on 2026-12-22. Two exceptions: **P-02 was changed on 2026-12-25,** when the first user's .NET version was known, and **P-41 to P-46 were decided on 2026-12-28,** after the trial with a graphics card.

| No. | Choice | Main alternative rejected, and why | Page |
| --- | --- | --- | --- |
| P-01 | Every module depends on `Core` only | Products referencing `Geo` and `World` directly: simpler wiring, but no module could be used alone | [10](10-modules-and-packages.md) |
| P-02 | Modules for `net8.0` and `net10.0`; demos and benchmarks for `net10.0` only | `net10.0` only: the first user's backend runs on .NET 8. `netstandard2.0`: wider reach, but no hardware vector types | [10](10-modules-and-packages.md) |
| P-03 | One class translates the application's inputs | Each module reads them itself: a changed reading would touch four modules | [20](20-shared-types.md) |
| P-04 | Modules share scene features, not triangles | One shared triangle mesh: too fine for PPI at long range | [20](20-shared-types.md) |
| P-05 | Ground and surface models are different types; buildings need ground | A flag and a warning: easy to overlook, and the error is invisible in the picture | [30](30-data-sources.md) |
| P-06 | Each building attribute has its own origin and an ordered list of sources | One height field with an "estimated" flag: no room for a second source or for roofs | [30](30-data-sources.md) |
| P-07 | Credits are a required part of every result and every file | A global credits text: wrong as soon as two sources are mixed | [30](30-data-sources.md) |
| P-08 | The world is a function of seed, place and time | A stepped simulation: conflicts with repeatability, overlap and concurrency | [40](40-simulation.md) |
| P-09 | Bit-identical on one machine; across systems results can differ slightly, how much is not measured | Bit-identical everywhere: needs own versions of the mathematical functions | [40](40-simulation.md) |
| P-10 | Ray tracing directly into the image, line by line | Raw signal simulation: far more cost than the required realism needs | [50](50-sar-pipeline.md) |
| P-11 | The ray-tracing interface takes batches of rays | "Render a block": faster on a card, but the physics exists twice | [50](50-sar-pipeline.md) |
| P-12 | Own ray tracer in C#, terrain as a height field | Embree: faster, but native and not C# | [50](50-sar-pipeline.md) |
| P-13 | Pixel sums in 64-bit integers | Floating-point sums: vary with the threads | [55](55-sar-image-formation.md) |
| P-14 | Weather and PPI share one spoke type and the range 0 to 1023 | Separate types: the same fields twice | [60](60-weather-mti-ppi.md) |
| P-15 | Tracks come through `ITrackSource` | Tracks built inside the scan: a tracker would need a rewrite | [60](60-weather-mti-ppi.md) |
| P-16 | No registration package and no background service | A hosting package: depends on every module | [70](70-backend-use.md) |
| P-17 | One terrain source per scene; different vertical datums are never combined without a conversion | Blending at the seam: hides a height step that is not real | [30](30-data-sources.md) |
| P-18 | Exported products contain no map identities or road geometry | Adding them for convenience: could turn a track export into a map database | [30](30-data-sources.md) |
| P-19 | Coverage by intervals between rays, halved where hits lie more than one pixel apart | A fixed number of rays per pixel: false shadows on slopes facing away. A limit of half a pixel: halves every slope facing away | [50](50-sar-pipeline.md) |
| P-20 | A virtual path at right angles to the view, with a notice | Refusing other headings: rejects most requests | [50](50-sar-pipeline.md) |
| P-21 | A SAR area must lie inside the aircraft's region | Cutting it: a partly empty image is hard to tell from a real one | [40](40-simulation.md) |
| P-22 | Height rules use no seed and no random variation | Variation per building: suggests knowledge that is not there | [35](35-height-and-terrain-rules.md) |
| P-23 | Water comes from the map before a source's coverage is judged | Requiring complete tiles: the lakeshore block would fall back to the 30 m model | [35](35-height-and-terrain-rules.md) |
| P-24 | Air targets fly closed loops, others make trips with stops | Trips for all: aircraft would stop in the air | [40](40-simulation.md) |
| P-25 | Separate seeds for what exists and for how it is measured | One seed: a new speckle pattern would also move the traffic | [40](40-simulation.md) |
| P-26 | An invented, versioned brightness profile without calibration | Published values: valid only for their own scene, band and angle | [55](55-sar-image-formation.md) |
| P-27 | Speckle and resolution in one filter step on the resolution cell | Independent noise per pixel: wrong pattern on a fine grid | [55](55-sar-image-formation.md) |
| P-28 | No radar exchange formats and no GeoTIFF in the first version | Writers without a consumer: work and licence questions for nobody | [55](55-sar-image-formation.md), [60](60-weather-mti-ppi.md) |
| P-29 | A moving vehicle lands where a standing point with the same range and range rate would lie | Shifting vehicles in the finished picture: loses hiding by buildings and the shadow that stays behind | [57](57-sar-moving-vehicles.md) |
| P-30 | The real speed over ground applies along the virtual path | Only its part along the path: nearly zero when flying towards the area, so unlimited displacement | [57](57-sar-moving-vehicles.md) |
| P-31 | A block without a measurement has a state of its own | The value 0 for both: clear sky and "not looked" could not be told apart | [20](20-shared-types.md) |
| P-32 | The orientation turns the picture's rectangle on the ground, never the look direction; calculated in the radar's grid, then transferred | Adding up directly in the turned grid: leaves a visible pattern | [53](53-sar-area-and-neighbours.md) |
| P-33 | A result's `SarSeries`, passed to the next request, fixes geometry, terrain source and speckle | Remembering earlier requests inside the library: results would depend on their order | [53](53-sar-area-and-neighbours.md) |
| P-34 | Scene content depends on objects and fixed cells, never on the requested area | Generating per request: trees and levels change from one image to the next | [53](53-sar-area-and-neighbours.md) |
| P-35 | The ground-range conversion follows the curved Earth | A flat reference plane: ground up to 4.3 m out of place at the far corner of a series | [55](55-sar-image-formation.md) |
| P-36 | Trips run only between points that can be reached from and to a home point within a share of the period | A nearer destination for routes that are too long: the target jumps at the next trip | [40](40-simulation.md) |
| P-37 | Bridge decks as a taut line over all clearances | One parabola: peaks in the middle instead of at the crossing | [35](35-height-and-terrain-rules.md) |
| P-38 | `Scene`, `Scan` and `SarArea` are classes with checked creation | Public records: `with` and shared lists get round the check | [20](20-shared-types.md) |
| P-39 | The cost limit counts rays while the image is made | Refusing by the greatest possible cost: refuses nearly every request | [50](50-sar-pipeline.md) |
| P-40 | If a graphics card fails, the whole image starts again on the processor; a stream with rows already out is broken off | Continuing on the processor: two versions in one image | [50](50-sar-pipeline.md) |
| P-41 | Technology for the graphics card: Vulkan through Silk.NET, in the package `Sar.Gpu` only | ILGPU: second choice, without the card's own ray tracing. ComputeSharp: Windows only. OptiX: one maker only, with licence terms of its own. OpenCL and WebGPU: no hardware ray tracing that works everywhere | [note 44](../44-radar-products-graphics-card.md) |
| P-42 | On the card the terrain is made of triangles, in the same search tree as the objects | A height field in a compute step: less memory on the card, but a second search to write and to test | [50](50-sar-pipeline.md) |
| P-43 | Scenes of vehicles are always prepared by the processor version | On the card: a small scene for every time step, and images could wait for each other's memory in a circle | [57](57-sar-moving-vehicles.md) |
| P-44 | The application makes the card's tracer and gives it to `SarImager` | Choosing a card automatically: `Sar` would need the package, and images would change without anyone asking for it | [50](50-sar-pipeline.md) |
| P-45 | One account of the card's memory per tracer: reserve first, wait up to 10 s, then the processor | Only looking at the free memory: several images see the same free memory. Going to the processor at once: the load of the moment would decide which tracer makes an image | [50](50-sar-pipeline.md) |
| P-46 | A series is strictly equal for `processor/1`; with an image from the card the tolerance of M7 holds | The strict promise for all: a card gives no fixed answer to ties. Tying a series to one tracer: the card can fail between two images | [53](53-sar-area-and-neighbours.md) |

## Questions answered with the approval

The approver chose (a), the recommendation, for all four on 2026-12-22.

1. **Default form of a SAR image.** (a) Ground range: equal metres, can be laid on a map; (b) slant range: as the radar measures. *Recommendation: a, with b selectable.* The frontend shows a map.
2. **What do the weather values 0 to 1023 mean?** (a) A plain scale without unit; (b) a rain rate in millimetres per hour. *Recommendation: a.* The simulated weather has no measured basis, and (b) would suggest one.
3. **Are estimated bridge heights acceptable?** The requirements ask for bridges that match OSM exactly. Position and course do, but OSM seldom has a height. (a) Estimate and mark, as for buildings; (b) leave out bridges without a height. *Recommendation: a.* With (b) nearly all bridges would be missing.
4. **What if the caller leaves out the beam width?** (a) Refuse the request; (b) use an invented width per mode, with a notice. *Recommendation: a.* The width sets the number of spokes and the accuracy of plots, so a guess would change results in a way that is easy to miss. The demo program shows sensible values.

## Risks

| Risk | Effect | Answer |
| --- | --- | --- |
| The C# ray tracer is slower than assumed | Long waits, small limits | Measured in slice S2, before the rest is built. Then vector instructions and wider trees; the first hit by drawing triangles as a further option |
| Road routes for a large region are slow at first | A slow first ground scan | Measured in slice W2; fallback in [40-simulation.md](40-simulation.md) |
| The invented brightness looks wrong | The first image is not accepted | The values are a table, changed by eye in slice S8 without touching the geometry |
| Ground estimated from a 30 m surface model is poor in towns | Buildings stand too high or too low, with wrong shadows | Marked in the result; error measured against the ground model at the test place |
| Almost all building heights are estimates | Shadows are correct for the assumed height, not for the real building | Marked with counts; the error is measured in slice S7; room for a further source |
| The lake is cut off or broken in the map extract | Wrong water level, or a fall back to the 30 m model | Checked first in slice S7. The test block names DGM1 as required, so a fall back fails loudly |
| Map outlines are broken or overlap | Holes, double walls | A tolerant triangulation; a building is drawn from its parts where they cover at least 90 % of it, otherwise with its outline as well ([35](35-height-and-terrain-rules.md)); broken outlines are skipped and counted in a notice |
| A PPI or MTI region needs map data for thousands of square kilometres | Memory, loading time | Coarse detail on request, tiles, a size limit |
| Users expect neighbouring images to join without a setting | Shadows that break at the edge look like a fault | The guide and the demo program show the series; the page explains why two free images differ |
| Displaced vehicles look like errors: an echo on a roof, a dark trace on the road | Users report a fault that is none | The guide explains it with the known example; the notice gives the number of vehicles drawn and displaced |
| Preparing for moving vehicles is forgotten in the first image | Step 5 changes finished code | Page 57 lists what the first image must contain; slice S4 checks it with a contribution made by hand |
| Two free images side by side use different terrain sources | Buildings, heights, trees and cars agree, but the ground below them differs. **Known limit** | A notice says so; a series or a named source prevents it |
| Things narrower than half a pixel along the path are missed | Posts and masts appear or not | Named in the guide; a finer pixel helps |
| The elevation model has no vertical walls | Sides of ramps, cuttings and underpasses are slopes one to three metres wide, and bright where they face the radar | Accepted; named in the guide. Measured on page [62](../62-radar-products-first-image.md) |
| A folder with thousands of elevation files, such as DGM1 of a whole federal state | Not measured. The coverage check looks through all files for each of up to 4,096 places, and the cache takes 3.8 MB for each DGM1 tile | To be measured before the first backend uses such a folder. Does not hold up `0.1.0`. Measured so far: 19 files, page [62](../62-radar-products-first-image.md) |
| Steep terrain costs more than the estimate for flat ground | Longer waits | The estimate is repeated with the real slopes; `MaxRays` stops an image |
| Halving creates many small batches | A graphics card would wait for the processor | Batches of a fixed size, filled from waiting lists (page 50); batches of up to 1,024 rays stay on the processor. Measured in the trial, page [65](../65-radar-products-graphics-card-gain.md) |
| A fault in the native interface of the card ends the process instead of throwing | The whole backend stops | Few, central places that take and release; a test that fails every step once; an independent review; the software device in CI. The application must ask for the card |
| Ray queries do not work on the software device in CI | Changes to the card's code would be tested by hand only | Tried first in slice C1, which stops for a decision if it fails |
| Only a card of one maker can be tested | Faults with other drivers show up at a user first | The guide names what was tested; every failure that the driver reports leads to the processor |
| A licence duty that the design does not foresee | Changes to result types | Credits carry duties as data; sources are never merged in storage |
| `Core` grows into a store for everything | Modules become coupled again | Rule in [10-modules-and-packages.md](10-modules-and-packages.md), and a public API file under review |

## Open measurements

- **First request for targets near the time limit of 30 s:** vessels at Lake Constance, radius 25 km, took 28.8 s in one run and 19.6 s in the run before; map requests and grids both took about twice as long, summed. Four grids built at once or other load on the machine: not separated. Ground targets are above 30 s at a radius of 50 km.
- **First MTI scan of ground targets on a fresh world, real map and terrain:** 25 km took 12.3 s and 23.5 s from two radar places, 50 km 38.4 s with the usual 30 s from one (no routes to wait for twice). From the other, 50 km was refused once after 30.0 s (routes not ready) and came 12.7 s later with the second attempt. With 10 minutes allowed it took 55.0 s, repeats 1.3 s at most; working set 2,675 MB at most. Decided: the limit of 30 s stays, nothing is rebuilt for it now.

- **PPI out to 50 km, 360 degrees, blocks of 50 m, real map and 30 m surface model:** 26 s for the first picture and 16 s for a repeat, working set 2,192 MB at most (2026-12-23, map tiles prepared before, computer shared, below normal priority). Before the readers of map tiles were used again it took 48 s and 36 s on the quiet computer.

## Possible improvements after 0.1.0

- **Measure how much results differ between Windows and Linux,** and state a figure if it is useful. Until then nothing is promised across systems.
- **The extract's border file as an input:** with its `.poly` file the share of an area outside the extract could be computed exactly; today it is estimated from empty cells and only for wide areas.
- **Vehicles stand for much of each 20-minute period;** more traffic on the move is a possible change after `0.1.0`.
- **Map features kept per tile, for a radar that moves:** a wide PPI picture reads the map tiles of its area again for each request, because the area has far more than the tile cache may hold. Only the finished land cover and water of each tile would be kept. After one minute of flight most of the area is the same. Estimated, not measured: 50 to 100 MB held.
- **Not planned: keeping the finished wide scene.** It lies in a frame with its origin below the radar, so it is of no use once the radar has moved. For an exact repeat the application can keep the finished picture. Measured on 2026-12-23 at 50 km: 0.3 s with a kept scene, 16 s without.
- **`SurfaceModelPolicy.Refuse` for every product:** SAR follows the policy that the application sets on its scene source. MTI and PPI set their own with each request, so `Refuse` does not keep them from using a surface model. Perhaps it should hold for all.
- **Why four images of 2 x 2 km at once give fewer per minute than two.** Seen in the trial, with the card and without it ([page 65](../65-radar-products-graphics-card-gain.md)). The cause was not looked for. Until it is known, the guide should not advise more than two large images at once.
- **One kind of exception for bad settings:** `SarOptions` throws `InvalidRequestException`; the options of `World`, `Mti` and `Ppi` throw `ArgumentException`. Perhaps `SarOptions` should throw like the others.

## Open licence questions

- How exported MTI tracks and raw PPI spokes are classed under the ODbL.
- Whether the published height and bridge rules meet ODbL section 4.6(b) for public images. The reading is that they may; it is not settled.

Neither stops building. Both must be answered, or named in the guide, before version `0.1.0` is finished.

## Experiments

None is needed before approval. The one number open at approval, rays per second in C#, does not decide between designs: the requirement already fixes C#, and P-10 to P-13 hold at any speed. Slice S2 has measured it: 2.5 to 4.2 million on one core (see [50-sar-pipeline.md](50-sar-pipeline.md)).
