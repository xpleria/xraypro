# Build order, milestones and the finished first version

classification: [ATTN-PUBLIC]

- **Scope:** In which slices is the library built, how is each one checked, and when is the first version finished?
- **Keywords:** build order, slices, milestones, done-check, first SAR image, release, criteria, demo program
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [plan, steps 3 to 5](../20-radar-products-plan.md); [requirements, "Constraints"](../../../../docs/02-requirements.md); the other pages of this design

Proposed. Nothing starts before the design is approved.

## Rules for every slice

- One branch, small enough to review in one sitting. Tests come with the code.
- Done means: its check passes, build and tests are green on Windows and Linux, public types are documented, and the public repository check passes.
- A slice that measures something records the figures with machine, settings and commit.
- A slice that shows a design error stops, and the design page changes first.

## Step 3: first SAR image

| Slice | Contents | Main files | Needs | Done when |
| --- | --- | --- | --- | --- |
| S1 Skeleton | Solution, build settings, automatic build on both systems, dependency test, public API file | `Directory.*.props`, `src/*.Core`, `src/*.Sar`, `tests/`, the build workflow | - | An empty library builds and tests on both systems; a forbidden reference makes the build fail |
| S2 Ray tracer | `IRayTracer`, tree, triangle test, height field, measuring program | `Sar/Tracing/`, `benchmarks/` | S1 | Equal to the test of every triangle on random scenes; no leak at edges; **rays per second and tree build time measured** |
| S3 Core | Frames, geodesy, sector, areas, `RequestConvention`, random numbers, credits, scene types | `Core/` | S1 | Published reference points and random vectors match; every row of the input table has a test, including each refusal |
| S4 Geometry of the image | Virtual path, exposure in the request, coverage by intervals, integer sums, `ImageGrid`, placement by point, slant range and polygon, orientation, series, both projections, blocks, cancellation | `Sar/Imaging/` | S2, S3 | Box: 67.11 m hidden ground and 73.10 m dark strip; slope facing away has no dark pixel; image not mirrored; two adjoining squares of a series equal one large image; same bits for any thread count |
| S5 Look of the image | Profile, double reflection, resolution, speckle, display, PNG with credits | `Sar/Appearance/`, `Sar/Output/` | S4 | Even ground gives the profile's value at any ray density; corner fixture at 141.421 m, counted once; speckle statistics, and speckle that continues across a shared edge; credits read back from the file |
| S6 Terrain data | GeoTIFF reader, UTM, coverage, gaps, water level, cache | `Geo/Elevation/` | S3 | A real DGM1 tile of the test place loads; the synthetic lakeshore stays on the first source; two datums do not mix |
| S7 Map data | PBF reader, tags, `height/1`, roofs, `bridge/1`, roads, scene assembly | `Geo/Map/`, `Geo/Rules/`, `Geo/Scenes/` | S6 | Worked examples of [35-height-and-terrain-rules.md](35-height-and-terrain-rules.md); the lake is complete; heights by origin for the test block; error of step 3 of the height rule measured |
| S8 First real image | Test block on DGM1, trees and parked cars placed per fixed cell, a command-line sample | `samples/` | S5, S7 | See milestone M2 |

S2 comes before S3 because its speed is the greatest unknown. S6 and S7 can run beside S4 and S5.

## Step 4: other modules

| Slice | Contents | Main files | Needs | Done when |
| --- | --- | --- | --- | --- |
| W1 Aircraft and air targets | `RadarWorld`, regions, trajectories, flight loops | `World/` | S3 | Overlap, moving and removing tests; position, heading and speed continuous |
| W2 Ground targets | Road network, routes, trips | `World/Ground/` | W1, S7 | No jumps where trips join; **first and repeated scan measured in a region of 100 km radius** |
| W3 Maritime targets and props | Water routes; trees and cars from the world seed | `World/Maritime/`, `World/Props/` | W1, S7 | Vessels never on land; props the same in two images |
| E1 Weather | Field, spokes | `Weather/` | S3 | Uniform cell; a cell drifts with the wind; values 0 to 1023 |
| M1 MTI | Detection, errors, visibility, `ITrackSource` | `Mti/` | W1 | One type per scan; crossing and hidden targets missing; statistics |
| P1 PPI | Line-of-sight walk, blocks | `Ppi/` | S7 | Wall on flat ground; hidden stretch empty; wide picture on the surface model |
| G1 Worldwide terrain | GLO-30 reader, `ground/1`, policies | `Geo/Elevation/` | S6 | Synthetic town; error against DGM1 at the test place measured |
| L1 Large images | Streaming, limits, waiting line, estimate | `Sar/Imaging/` | S8 | A 5 x 5 km image within the memory limit; cancelled within 250 ms; estimate within 25 percent of the real memory |
| D1 Demo program | C# web backend with a plain page showing all products and their credits; states true north as the direction reference | `samples/Xpleria.Xraypro.Demo/` | all of step 4 | Runs from the instructions alone on both systems |

E1 needs only S3 and can run beside step 3, as can W1 and M1. The demo page is plain HTML: the frontend of the first user is a separate project.

## Step 5: moving vehicles in SAR, then the release

| Slice | Contents | Main files | Needs | Done when |
| --- | --- | --- | --- | --- |
| V1 Place and smear | Exposure, the rule of page 57, vehicles inside the area | `Sar/Moving/` | S8, W2 | The six known answers; a standing vehicle in its true place |
| V2 Shadow and surroundings | Time steps, weakened shadow, larger search area, small scenes outside the area | `Sar/Moving/` | V1 | Shadow at the true place; echo without shadow and the reverse; same vehicles as MTI; added time measured |
| R1 Release | Guide per module, known limits, change list, tag | `docs/`, `README.md` | all | The criteria below |

## Milestones

| Milestone | Reached with | Check |
| --- | --- | --- |
| M1 The geometry is right | S1 to S4 | All known answers for shadow, slope, layover and orientation pass on both systems. The measured speed replaces the guess in [50-sar-pipeline.md](50-sar-pipeline.md), and the size limits are set from it |
| M2 First real image | S5 to S8 | The test block on DGM1, with the shares of tagged, level-based and estimated heights. Position of five recognisable buildings checked against the map. Two adjoining squares match along the shared edge: content without a series, pixels with one. Time and memory on a named machine. **The approver accepts the look** |
| M3 A living world | W1 to W3, E1, M1 | Two aircraft with overlapping regions; a hundred mixed requests in any order give the same results; first ground scan measured |
| M4 All products | P1, G1, L1 | Each product module works without `Geo` and `World`; a SAR image somewhere without a ground model, with its marks |
| M5 Moving vehicles | V1, V2 | A vehicle with known speed and direction appears at the calculated displacement and smear, a standing one in its true place, and an image and an MTI scan of one moment show the same vehicles |
| M6 First version | D1, R1 | The criteria below |

If M1 shows less than a tenth of the assumed speed, work stops for a decision: smaller limits, or more effort on the tracer. At that speed the 1 km image with 0.5 m pixels would take 50 seconds.

## The first version is finished when

1. SAR with moving vehicles, MTI (three types), weather and PPI answer requests as the requirements describe, for the test place, on Windows and Linux.
2. Every known-answer, repeatability and concurrency test in [80-testing.md](80-testing.md) passes on both systems.
3. Each module's smallest setup from [10-modules-and-packages.md](10-modules-and-packages.md) runs as a sample.
4. The demo program runs from a fresh copy of the repository with the written steps, and shows every product with its credits.
5. The documentation contains: getting started, a page per module, how to obtain the data, the licence duties of a user, the height and bridge rules, and the known limits.
6. Measured times and memory are published with the machine they come from.
7. The licence questions listed as open are answered, or the guide names them as open and says what a user should avoid.
8. The approver has accepted the first image and the demo program.
9. The version is tagged on GitHub with a change list. Proposed number: `0.1.0`, because the public types may still change after first use.

Not part of it: a published package, a graphics-card version, a tracker, exchange formats, and city models as a height source.
