# Build order, milestones, version 0.1.0 and finished

classification: [ATTN-PUBLIC]

- **Scope:** In which slices is the library built, how is each one checked, and when are version `0.1.0` and the project finished?
- **Keywords:** build order, slices, milestones, done-check, first SAR image, release, criteria, demo program
- **Status:** forge: active
- **Updated:** 2027-01-01
- **Sources:** [plan, steps 3 to 6](../20-radar-products-plan.md); [requirements, "Constraints"](../../../../docs/02-requirements.md); the other pages of this design

Approved on 2026-12-22. Building has started.

## Rules for every slice

- One branch, small enough to review in one sitting. Tests come with the code.
- Done means: its check passes, build and tests are green on Windows and Linux, public types are documented, and the public repository check passes.
- A slice that measures something records the figures with machine, settings and commit.
- **Shared files have one owner, the lead engineer:** the solution file, `Directory.*.props`, the public API files, everything in `Core`, and the build workflow. A slice that needs a change there asks for it, and it is merged as a small change of its own before the slice.
- "Needs" in the tables lists slices that must be merged first.
- A slice that shows a design error stops, and the design page changes first.
- **`Core` in slice S3** is written by the senior developer and reviewed by the lead engineer, so that S2 and S3 can run at the same time. After S3 the rule above applies again.

### Conditions of the approval

1. **Settled on 2026-12-25:** `net10.0` as the only target was provisional until the first user's version was known. It is .NET 8, so the modules support .NET 8 and .NET 10 from `0.1.0` on ([page 10](10-modules-and-packages.md#target-framework)).
2. The rays per second measured in S2 go to the approver at once, whatever the result. The measurement runs on a machine that is otherwise idle.
3. The independent reviewer gets the code of S4 with rows H-01 to H-10 of the [design review](../60-radar-products-design-review.md) as a checklist, because no independent reviewer has seen those corrections.
4. The first real image (M2) goes to the approver together with the map section, before it counts as accepted. Earlier pictures are marked as test images.
5. S6, E1, W1 and M1 run beside the image slices, as long as the reviews keep up.

## Step 3: first SAR image

| Slice | Contents | Main files | Needs | Done when |
| --- | --- | --- | --- | --- |
| S1 Skeleton | Solution, build settings, automatic build on both systems, dependency test, public API file | `Directory.*.props`, `src/*.Core`, `src/*.Sar`, `tests/`, the build workflow | - | An empty library builds and tests on both systems; a forbidden reference makes the build fail |
| S2 Ray tracer | `IRayTracer`, tree, triangle test, height field, measuring program | `Sar/Tracing/`, `benchmarks/` | S1 | Equal to the test of every triangle on random scenes; no leak at edges; the contract tests pass, among them the diagonal of a terrain cell with the order of its corners, and `RayTracerException` for a failed call; **rays per second and tree build time measured** |
| S3 Core | Frames, geodesy, sector, areas, `RequestConvention`, random numbers, credits, scene types | `Core/` | S1 | Published reference points and random vectors match; every row of the input table has a test, including each refusal; the region cuts by ground distance; `Scene`, `Scan` and `SarArea` cannot be changed after creation |
| S4 Geometry of the image | Virtual path, coverage by intervals, integer sums, `ImageGrid`, placement by point, slant range and polygon, orientation, series, both projections, blocks, batches with waiting lists, cancellation, delivery of rows to an `ISarImageSink` | `Sar/Imaging/` | S2, S3 | Box: 67.11 m hidden ground and 73.10 m dark strip; slope facing away has no dark pixel; image not mirrored; two adjoining squares of a series, taken from an area resolved beforehand, equal one large image in either order; a contribution with a weight and a foreign target line arrives once in a streamed image; a custom profile cannot overflow the sums; `ImageGrid` there and back within 1 mm on a line 10 km beside the anchor; an interval of width 0 fills one pixel; the requested point's column in a slant-range image; the sink tests, with a simple sink that collects rows; an object on a slope facing away is found by its height; same bits for any thread count |
| S5 Look of the image | Profile, double reflection, resolution, speckle, display, PNG with credits. `MaxPixels` and `MaxMemoryBytes`, both checked before tracing, the second again with the real size of scene, tree and material grid; a limit for the list of distant contributions | `Sar/Appearance/`, `Sar/Output/`, `Sar/Imaging/` | S4 | Even ground gives the profile's value at any ray density; corner fixture at 141.421 m, counted once; speckle statistics against the finite filter, not the continuous curve, and speckle that continues across a shared edge; credits read back from the file; an image above either limit is refused with the limit and the value needed |
| S6 Terrain data | Reader for GeoTIFF and XYZ tiles, UTM, coverage, gaps, water level, cache | `Geo/Elevation/` | S3 | A real DGM1 tile (XYZ) and the GLO-30 tile (GeoTIFF) of the test place load; the synthetic lakeshore stays on the first source; two datums do not mix; margin and requested area told apart; every credit has its `DatasetUrl` |
| S7 Map data | PBF reader, tags, `height/1`, roofs, `bridge/1`, roads, scene assembly; the check for outlines that cross themselves moves from `Sar` to `Core`, so that broken outlines are skipped and counted here | `Geo/Map/`, `Geo/Rules/`, `Geo/Scenes/` | S6 | Worked examples of [35-height-and-terrain-rules.md](35-height-and-terrain-rules.md); a tagged height below an underside from a level; a roof tag on a garage; a bridge over a sloping lower bridge; a deck with mapped height; no height of a scene lies outside its `HeightExtent`; the lake is complete; heights by origin for the test block; error of step 3 of the height rule measured |
| S7b Height bounds | Stored extremes of terrain files and map tiles, so that heights over 100 km are known without loading them | `Geo/Elevation/`, `Geo/Map/` | S7 | Never narrower than the loaded scene, on random areas; below 1 s for 100 x 100 km once stored |
| W0 Props | Trees and parked cars per fixed cell, from the world seed: the class `PropSource`, usable without `RadarWorld` | `World/Props/` | S3, S7 | Props the same in two overlapping areas and at two times; none within 10 m of a road node |
| S8 First real image | Test block on DGM1 with props, a command-line sample | `samples/` | S5, S7b, W0 | See milestone M2. Time compared with the invented town: if relief and towers cost much more, the greatest height per line comes before L1 |

W0 belongs to `World` but is built here, because the first image needs trees and parked cars. S2 comes before S3 because its speed is the greatest unknown. S6 and S7 can run beside S4 and S5.

## Step 4: other modules

| Slice | Contents | Main files | Needs | Done when |
| --- | --- | --- | --- | --- |
| W1 Aircraft and air targets | `RadarWorld`, regions, trajectories, flight loops | `World/` | S3 | Overlap, moving and removing tests; position, heading and speed continuous |
| W2 Ground targets | Road network, routes, trips | `World/Ground/` | W1, S7 | No jumps at period borders in either query order; every trip fits its period; the time limit works and a second attempt continues; the same rule for decisions at a threshold on both systems; too short a period is refused; **first and repeated target query (`GetTargetsAsync`) measured in a region of 100 km radius** |
| C1 Sea | Water areas from OSM coastlines, also where the extract cuts them | `Geo/Map/` | S7 | Land and sea on the correct sides, with islands; a coastline cut by the extract; the level of the sea |
| W3 Maritime targets | Water routes | `World/Maritime/` | W2, C1 | Vessels never on land; every trip fits its period |
| E1 Weather | Field, spokes | `Weather/` | S3 | Uniform cell; a cell drifts with the wind; values 0 to 1023; blocks with some invalid samples; limit on blocks in total, states included, refused before memory is taken, with advice on beam or block length |
| M1 MTI | Detection, errors, visibility, `ITrackSource` | `Mti/` | W1 | One type per scan; crossing targets without a plot but with a track, hidden ones without either; approaching and receding alike, in ground mode with certain detection; statistics. Ground and maritime targets come from a hand-made source until W2 and W3 are merged |
| P1 PPI | Line-of-sight walk, blocks | `Ppi/` | S7, G1 | Wall on flat ground; hidden stretch empty; step length does not change the brightness; a partly valid block judged by area; the limit on blocks as in E1; wide picture on the surface model |
| G1 Worldwide terrain | GLO-30 reader, `ground/1`, policies | `Geo/Elevation/` | S6 | Synthetic town; no cell without an estimate keeps the surface height; error against DGM1 at the test place measured |
| L1 Large images | `MaxRays`, waiting line, estimate, the PNG writer as a sink for large images, final values of `MaxPixels` and `MaxMemoryBytes`; a greatest height per image line instead of one for the scene (see [50](50-sar-pipeline.md)); less memory allocated in passing while the material grid is built (930 MB at 5 x 5 km); a turned picture returned in memory shares its memory with the result (0.5 GB less at 5 x 5 km, where it takes 109 s instead of 40 s because only a few threads fit) | `Sar/Imaging/` | S8 | A 5 x 5 km image within the memory limit; cancelled within 250 ms; `MaxRays` stops an image; the memory counted for an image is never below the real use (changed on 2026-12-23, reason and measurements on [50](50-sar-pipeline.md)); the same check value as before for every picture of the measurement, also turned and with a mast inside the image; with a mast outside, about the time without one |
| D1 Demo program | C# web backend with a plain page showing all products and their credits; states true north as the direction reference | `samples/Xpleria.Xraypro.Demo/` | S8, W1, W2, W3, E1, M1, P1, G1, L1 | Runs from the instructions alone on both systems; 64-bit numbers, written with `System.Text.Json`, reach the page unchanged |

E1 needs only S3 and can run beside step 3, as can W1 and M1. The demo page is plain HTML: the frontend of the first user is a separate project.

### Release of version 0.1.0

| Slice | Contents | Main files | Needs | Done when |
| --- | --- | --- | --- | --- |
| R1 Release | Guide per module, known limits, change list, **third-party notices** for every shipped package, tag | `docs/`, `README.md`, `THIRD-PARTY-NOTICES.md` | D1 | The criteria for `0.1.0` below; the notices match the packages the build really references |

## Step 5: moving vehicles in SAR

| Slice | Contents | Main files | Needs | Done when |
| --- | --- | --- | --- | --- |
| V1 Place and smear | Exposure, the rule of page 57, vehicles inside the area | `Sar/Moving/` | R1 | The six known answers; a standing vehicle in its true place |
| V2 Shadow and surroundings | Time steps, weakened shadow, larger search area, small scenes outside the area | `Sar/Moving/` | V1 | Shadow at the true place; echo without shadow and the reverse; entry from behind the far edge; same vehicles as MTI; added time measured |

It follows `0.1.0`, although S8 and W2 would be enough to start: it changes finished image code, and the first release should not wait for it.

## Step 6: graphics-card version

| Slice | Contents | Main files | Needs | Done when |
| --- | --- | --- | --- | --- |
| C1 Tracer on the card | New package `Sar.Gpu` with `VulkanRayTracer`: choice of the card, sending the scene, search tree with the terrain as triangles, ray queries, small batches on the processor, time limit, release of everything after a failure. CI job with a software device. The build rule `XRP0001` allows `Sar.Gpu` to refer to `Sar` | `src/*.Sar.Gpu`, `tests/*.Sar.Gpu.Tests`, the build workflow | V2, the trial | The same contract tests as the processor version pass on a card **and** in CI on the software device; the tests with a simulated card for C1 on [page 80](80-testing.md#graphics-card); time for rays, copying, waiting and sending the scene measured separately; the cause of the 63 and 20 unexplained pixels of the trial found, or written down what was ruled out; independent review |
| C2 Whole images | In `Sar`: `FallBackToProcessor`, the notice, the restart, vehicle scenes on the processor, `Tracer` in header and image. In `Sar.Gpu`: the account of the card's memory, the new attempt after a loss. Guide and example | `src/*.Sar.Gpu`, `src/*.Sar`, `docs/` | C1 | Milestone M7; the three failure tests and the tests of the account; **the long run; the comparison for the other kinds of image** (turned, slant range, several layers, moving vehicles, neighbours of a series); images without a card tracer the same as before, bit for bit; **the change list for `0.3.0` names the two changes that also reach an application's own `IRayTracer`:** scenes of vehicles no longer go to it, and by default its failure leads to the processor instead of an exception; independent review |

- **First thing in C1: the CI job with the software device,** because it is the uncertain part. If ray queries do not work there, C1 stops for a decision.
- **C2 starts after C1 is merged.** Until C2 is merged, `Sar.Gpu` is not ready for use: a card without enough memory or a lost card ends the image with an exception. It can also give a wrong image without any message: in tests of a later version the card was lost twice and one image was wrong. The cause is not known yet.
- **The code is written new.** The trial shows what works; it has no limits, no way back and does not release everything.
- **The independent review of both slices looks above all at:** memory and handles released in every error path, use from several threads, a lost device, cancelling while waiting.
- The long run, the comparison and the final times are described on [page 80](80-testing.md#checks-by-hand-for-c2).

The interface was checked on paper against six technologies ([note 44](../44-radar-products-graphics-card.md)), and the trial used it on a card without a change.

**Decided on 2026-12-28: C1 and C2 are built.** The trial that was agreed on 2026-12-23 passed both limits ([page 65](../65-radar-products-graphics-card-gain.md#final-times)). How they work is on [page 50](50-sar-pipeline.md#the-graphics-card-version). Adding up on the card is not part of them.

## Milestones

| Milestone | Reached with | Check |
| --- | --- | --- |
| M1 The geometry is right | S1 to S4 | All known answers for shadow, slope, layover and orientation pass on both systems. Time and memory of a whole image are measured, and the size limits are set from them |
| M2 First real image | S5 to S8 | The test block on DGM1, with the shares of tagged, level-based and estimated heights. Position of five recognisable buildings checked against the map. Two adjoining squares match along the shared edge: content without a series, pixels with one. Time and memory on a named machine. The tolerance for the graphics-card version is recorded. **The approver accepts the look** |
| M3 A living world | W1 to W3, E1, M1 | Two aircraft with overlapping regions; a hundred mixed requests in any order give the same results; first ground scan measured |
| M4 All products | G1, P1, L1 | Each product module works without `Geo` and `World`; a SAR image somewhere without a ground model, with its marks |
| M5 Version `0.1.0` | D1, R1 | The criteria for `0.1.0` below |
| M6 Moving vehicles | V1, V2 | A vehicle with known speed and direction appears at the calculated displacement and smear, a standing one in its true place, and an image and an MTI scan of one moment show the same vehicles. All rows "SAR, moving" and "SAR and MTI" of [80-testing.md](80-testing.md) pass |
| M7 Graphics card | C1, C2 | All reference tests pass. The image of the test block agrees with the processor version within the tolerance recorded at M2, and from request to finished image, scene upload included, it is at least **1.15 times** as fast for 1 x 1 km and **1.3 times** for 2 x 2 km, both with real data, on a named configuration with processor and card |

**The tolerance for M7** is fixed at M2, before any graphics-card code exists: the processor version makes the test block twice, the second time with its rays shifted by half their spacing along the line. What differs between the two is what sampling leaves open. The limits are **0.13 dB** for the 99th percentile of the difference per pixel, over the pixels above the noise floor, and **0.001 %** of the pixels for the shadow mask (see [50-sar-pipeline.md](50-sar-pipeline.md)).

If the 1 km image with 0.5 m pixels takes more than 50 seconds at M1, work stops for a decision: smaller limits, or more effort on speed. Tracing alone takes about 1.7 seconds of that, calculated from the speed measured in S2.

## Version 0.1.0 is finished when

**Decided:** `0.1.0` contains all modules without a graphics card, the demo program and the documentation.

1. SAR of the standing world, MTI (three types), weather and PPI answer requests as the requirements describe, for the test place, on Windows and Linux.
2. Every known-answer, repeatability and concurrency test in [80-testing.md](80-testing.md) that belongs to the slices up to R1 passes on both systems. The rows "SAR, moving" and "SAR and MTI" belong to M6, the tests on a card to M7.
3. Each module's smallest setup from [10-modules-and-packages.md](10-modules-and-packages.md) runs as a sample.
4. The demo program runs from a fresh copy of the repository with the written steps, and shows every product with its credits.
5. The documentation contains: getting started, a page per module, how to obtain the data, the licence duties of a user, the height and bridge rules, and the known limits, among them that moving vehicles are still missing in SAR images.
6. Measured times and memory are published with the machine they come from.
7. The licence questions listed as open are answered, or the guide names them as open and says what a user should avoid.
8. The approver has accepted the first image and the demo program.
9. The version is tagged on GitHub with a change list and the third-party notices.

### Steps of the release

Proposed on 2026-12-23. Everything but the tag is one commit, merged like any other:

1. `Directory.Build.props`: `0.1.0-dev` becomes `0.1.0`. It is the only place with the number; every product and PNG file then names `0.1.0` and the commit.
2. The lines of each `PublicAPI.Unshipped.txt` move to `PublicAPI.Shipped.txt`.
3. `CHANGELOG.md`: the date instead of "not released yet". `README.md`, section "State", and the guide's index: there is a version now.
4. The sentence that the review is not finished goes from `README.md`, `CHANGELOG.md` and the guide's page of limits, if the review is finished.
5. When the build is green on both systems: start the workflow `Real data` once by hand on the merge commit; it must succeed on both, with no more than slight differences ([80-testing.md](80-testing.md#real-data)). Then the tag `v0.1.0` on the merge commit, and a release on GitHub with the change list and a link to the third-party notices.
6. The next commit sets `0.2.0-dev`.

`0.2.0` follows the same steps with its own numbers.

## The project is finished when

**Decided,** in this order:

1. Version `0.1.0` is released (M5).
2. Moving vehicles appear in SAR images (M6).
3. The graphics-card version is built (M7). The processor version stays and is used where no suitable card exists.
4. Both additions are released with a tag, change list and updated guide. Proposed numbers: `0.2.0` and `0.3.0`.

Not part of it: a published package, a tracker, exchange formats, and city models as a height source.
