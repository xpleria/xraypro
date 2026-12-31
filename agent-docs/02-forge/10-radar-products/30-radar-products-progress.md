# Forge progress: radar products

classification: [ATTN-PUBLIC]

- **Scope:** What is the current state of this workstream, and what are the next actions?
- **Keywords:** radar products, progress, status, verified, blockers, next actions, awaiting owner check
- **Status:** forge: active
- **Updated:** 2026-12-31
- **Sources:** [plan](20-radar-products-plan.md)

This file is the single source of status for the topic.

**Goes on since 2026-12-31** after a pause of one day. Step 1 of the [handover](#handover-2026-12-30), the marker in the library, is done. Next: `RayCheck.Require` in Release builds, then a dry run of the next trial without a card.

## Verified done

- Documentation trees and the public repository gate are set up.
- [Note 41](41-radar-products-data-sources.md), data sources and licences. The Orchestrator compared the licence quotes for LGL data, Copernicus GLO-30 and the main ODbL sections with the publishers' texts: they match, and both elevation sources allow commercial use. The other sources in the note were not checked a second time.
- [Note 42](42-radar-products-sar-geometry.md), SAR image geometry. The Orchestrator recalculated its worked examples and they agree, except the wall-ground reflection, which was checked by reasoning only. The published backscatter figures were not checked a second time; the note itself marks them as scene observations, not material constants.
- [Note 43](43-radar-products-radar-formats.md), radar data and exchange formats. The Orchestrator compared the main encoding values and the reuse notice with the five EUROCONTROL documents: they match. The NOAA document, the performance figures and the other sources were not checked a second time.
- [Note 44](44-radar-products-graphics-card.md), graphics-card technologies. The Orchestrator checked the versions, dates and target frameworks of the four main packages, the licences of Silk.NET, ILGPU and the Vulkan loader, and the OptiX notification duty with the publishers: they match. Nothing was run on a graphics card, and the other sources were not checked a second time. The choice of technology was decided on 2026-12-28: Vulkan through Silk.NET.
- [Note 45](45-radar-products-test-references.md), published reference values for tests. The Orchestrator recalculated all fourteen from standard formulas: they agree within their printed digits, the geodesic lines within 0.02 mm, and the three Philox vectors exactly. No second published pair for EPSG:25832 was found, and none near the test place.
- [Note 45](45-radar-products-test-references.md#local-input-data-for-s6-and-s7) records the verified DGM1 package dates and contents: six archives, 19 XYZ subtiles, 2020 source currency and 2023 updates. Three missing XYZ subtiles leave roughly 1.7% of the test box uncovered; the approved lakefront block is outside the gap. The GLO-30 tile and regional OSM extract cover the full box. The Orchestrator recalculated all eight checksums and read the three DGM1 subtiles at the test block: the block lies in a complete subtile, the uncovered strip begins about 600 m south of it, and the lake carries measured heights of about 394.65 m. **The tiles are delivered as XYZ text, not as GeoTIFF;** the design of slice S6 was changed for that.
- Slice S2, ray tracer, merged on 2026-12-22. The Orchestrator reviewed the code and compared it with a separate search in double precision: 51,840 triangles 7.5 km from the origin, 15,000 rays, no difference on the 14,601 rays clear of edges; none of 1,000,000 rays aimed at corners and lines of the terrain passed through. Speed, measured by the lead engineer in two runs on an otherwise idle machine: 2.5 to 4.2 million rays per second on one core, 22 to 39 million on all cores of a Core i7-12700K (measured again in S4, after a fault on efficiency cores was fixed); details on [page 50](50-radar-products-design/50-sar-pipeline.md).
- Slice S3 (`Core`), merged on 2026-12-22 at `0551369`: 143 tests, build green on Windows and Linux. Reviewed by the lead engineer. The Orchestrator compared 20,000 random placements at `22e274c` with a separate calculation: centre at most 1.8 cm off the requested slant range up to 200 km away, sizes within 4 mm, directions and neighbours right. Polygons were not part of that comparison.
- Slice S6 (terrain data), merged on 2026-12-22 at `673ed01`: 194 tests, build green on Windows and Linux. The Orchestrator compared it with a separate calculation from the raw tiles. DGM1: 8.0 million corners on 1 m grids across four files, difference below 1 mm, also at the seams; 106,530 corners shared by two requests had the same bits. GLO-30: 7,998 corners, difference 0.02 mm. **Not checked on real data:** lake outlines and water levels.
- **Faster terrain grid** (follow-up to S6), merged on 2026-12-22 at `fe6b127`: 213 tests, build green on Windows and Linux. Checked by the Orchestrator on the real tiles, three runs on a Core i7-12700K with nothing else of the crew running:
  - 1 km² at 1 m: 0.23 to 0.92 s (before 3.1 s). The goal of 0.5 s is met in half of the runs. 7 km²: 1.6 to 1.9 s with 5 s of processor time and 300 MB allocated (before 24 to 34 s and 977 MB).
  - Listing 19 DGM1 files takes 5 s, but took 18 s in the very first run, probably because the files were not in memory yet; with the index 0.2 s.
  - Heights differ from the merged code before by at most 0.21 mm, and from the separate calculation by less than 1 mm (8.0 million corners). No corner changed between data and no data; 106,530 shared corners have the same bits.

## Built but unverified

- The approved design, on paper only: [50-radar-products-design/](50-radar-products-design/00-radar-products-design-index.md). The Orchestrator accepted the structure of its first part and asked for corrections, which are included. The independent review of the whole design asked for changes. They are written, and so are the ten corrections from the second check, which the Orchestrator compared with the pages; findings, rulings and answers: [60-radar-products-design-review.md](60-radar-products-design-review.md).

**The independent review of the code is done, 2026-12-26.** Other AI models than the ones that wrote the code read all modules; no person reviewed it. 18 faults are fixed (`966e2b6`, `3d0b08a`, `195f7f1`, merged as `476e51e`). 8 findings are documented: seven are listed under [For later versions](#for-later-versions), and for `MaximumRangeMetres` the description in the code was corrected.

- **S4, image geometry** (`e98348b`): both reviewers read `dab97f1` and asked for changes ([page 61](61-radar-products-s4-code-review.md)). The changes are made and were checked by reviewers of the implementer's own model family. The review of 2026-12-26 read them with the rest of `Sar`. The Orchestrator counted the dark strip behind the box in the first picture (`9fd6a67`): 145 fully dark pixels of 0.5 m and two partly dark ones, which fits the calculated 73.10 m.
- **Read in the review of 2026-12-26,** each named with its merge into `main`:
  - S7, map data (`637aa64`), with its follow-ups: `05a801b`, roof levels `a6cb95c`, stored water levels `c14bebd`, buildings without a floor above ground `16f782d`, bridge rule, sort on disk and water tiles `2aee15a`, bridges in several pieces `f1aced8`, map tiles in memory `39580de`, index of building parts `bb33c75`, outline beside small parts `4d7f445`, early removal of the sort's files `1fb1974`
  - S7b, height bounds, and W0, trees and parked cars (`ff63918`)
  - W1, radar aircraft and air targets (`a3461d8`)
  - M1, MTI (`f0afe31`)
  - W3, maritime targets (`069e098`)
  - S5, look of the image (`eba6892`)
  - E1, weather (`0a29f58`)
  - Early coverage check (`37e6f09`), and the water index for the terrain grid (`910ebe6`)
  - C1, sea from coast lines (`a4cb3c3`, `80259cc`)
  - S8, first real image, and the roof rule (`0591888`); terrain border test and marks in the picture (`92c2335`)
  - W2, ground targets on the road network (`cc50794`)
  - Faster repeated MTI scan (`0240b05`)
  - Faster sort of a map extract (`0f72f11`, merged as `415968c`): 151.9 s instead of 555.3 s, tiles identical
  - G1, worldwide terrain (`b763466`)
  - The setting `Objects`, single objects or areas (`d028148`)
  - L1, large images (`861d090`). Not measured: 5 x 5 km of real terrain and buildings
  - Merged after `861d090`: P1, PPI (`7274718`); track course of standing targets (`f0b36ce`); less memory for wide scenes (`4acd5f5`); D1, web demo (`a17fd19`); ground estimate `ground/2` (`3924138`); wide picture without bridge decks (`c5f75e7`); one reader and one writer for many map tiles (`d7c4ba4`, `8e714bf`); usual elevation of each product (`8c3f39c`); notices in plain words (`fc5b4a1`); heights of false MTI plots and of far terrain (`96a729d`); the region's edge over the curved Earth (`39b7da5`)
- **Under "Verified done", and read in the same review:** S2 (`1683114`), S3 (`52bcd0e`), S6 (`4a352aa`) and the faster terrain grid (`e9bc6d4`). What else was checked there, and by whom, is in their entries.

## Broken

- **The graphics card version, `Sar.Gpu`:** a real card can report work as done whose answer is not there. Cause not found, see [Handover](#handover-2026-12-30).

## Blockers

- Slice C2 and `0.3.0` wait for the cause of that fault.

## Standing list

- **Accepted:** the design, 2026-12-22, with conditions on [the build order page](50-radar-products-design/85-build-order.md); slice S1 (skeleton), checked and merged by the Orchestrator on 2026-12-22: seven empty modules with test projects, the build workflow, the module rule and the public API files (`bbf8def`); the first real image (milestone M2), 2026-12-23; the demo page at `fcdb150`, 2026-12-23
- **Merged into `main`:** S1 to S8, S7b, W0 to W3, M1, E1, C1, L1, G1, P1, D1, the documents of R1, the setting `Objects` of a scene request and the modules on .NET 8 beside .NET 10 (`6274ed2`, [page 10](50-radar-products-design/10-modules-and-packages.md#target-framework)); commits under "Built but unverified"
- **Moving vehicles (V1 and V2, milestone M6), merged on 2026-12-27 at `025ea01`,** with the guide and the demo, for .NET 8 and .NET 10: echoes, vehicles from outside the scene (`OutsideVehicles`) and the shadow (`VehicleShadows`). The independent review is done, and its findings are fixed or named as known limits. At `1e2713c` all tests passed on Windows, and four images with real data were compared with those from before the merges
- **The climb of roads for SAR and MTI, merged on 2026-12-27 at `de2ad01`,** [page 58](50-radar-products-design/58-climb-of-roads.md)
- **Real data on both systems:** the workflow `Real data` is merged (`ed953b6`). The demo answered every product with real data on Windows and Linux on 2026-12-23, on 2026-12-26 with version `0.1.0` and on 2026-12-27 with version `0.2.0`, each time with almost no difference ([page 80](50-radar-products-design/80-testing.md#real-data))
- **Accepted, not merged:** none
- **Implemented, awaiting owner check:** none yet
- **Blocked on an owner answer:** none yet
- **Milestone M3:** met. The first ground scan is measured at 10, 25 and 50 km from two radar places ([page 90](50-radar-products-design/90-choices-and-risks.md)).
- **Milestone M5:** met on 2026-12-26 with R1, the release: [version `0.1.0`](https://github.com/xpleria/xraypro/releases/tag/v0.1.0), tag `v0.1.0` on `7908e1f`. Of the nine criteria on [the build order page](50-radar-products-design/85-build-order.md), these were met after the dry run: 1, every product for the test place on Windows and Linux; 6, the times and memory of images, target requests, weather scans and ground pictures are in the guide with their machine; and 8, the first image and the demo are accepted
- **Version `0.2.0`:** [released](https://github.com/xpleria/xraypro/releases/tag/v0.2.0) on 2026-12-27, tag `v0.2.0` on `36b6fc3`
- **Version `0.2.1`:** the seven modules as NuGet packages with the code of `0.2.0`, tag `v0.2.1` on `887d898`, 2026-12-29. `Sar.Gpu` is not packed until it is ready for use. For the next release, the date in the changelog and the links in the package readmes change together; a test checks it
- **In work:** step 6, the graphics card: stage A of the trial [passed its limits](65-radar-products-graphics-card-gain.md#5-results-of-stage-a) on 2026-12-27, and the images of stage B, with real hits from the card, are [inside the tolerance](65-radar-products-graphics-card-gain.md#6-stage-b-real-hits-from-the-card). Stage B [passed its limits](65-radar-products-graphics-card-gain.md#final-times) on 2026-12-28: 1.41 and 1.64 times as fast. **Decided the same day: C1 and C2 are built,** as on [page 66](66-radar-products-sar-gpu-proposal.md). The design pages are merged. **C1 is written** on the branch `slice/sar-gpu-tracer`: CI is green, the emulated card included, and on the real card the tests pass and the images are [those of the trial](65-radar-products-graphics-card-gain.md#8-slice-c1-on-the-real-card). It is merged at `a9f3e70`, 2026-12-28. C2 is on the branch `slice/sar-gpu-fallback`, not merged: in long trials one image was wrong without a message and the card failed twice, cause not known
- **Queued:** none

## Notes for S5

- **Order of work, proposed:** the limits first, because the list of distant contributions needs `MaxMemoryBytes`; then the profile with double reflections, resolution, speckle, display, PNG.
- **The limits are in the code** (`SizeLimits`). `IRayScene` got a new member for it, `SizeBytes`.
- **`DistantContributions` counts towards `MaxMemoryBytes`** and refuses beyond it. Double reflections that land in another block use it. If images are refused for it, contributions to the same pixels can be added together.
- **Double reflections are in the code** (`LineTracer`), also for rows beside the image (`ImageFrame.BorderRows`). The two parts are not kept apart; page 55 says how to get them from two images. **The brightness profile can be exchanged** (`SarOptions.Brightness`, default `VisualBrightness`, `visual/2`).
- **At most two refusals for memory in a row** are possible, each with a coarser pixel: before loading, and with the scene. The second leaves room for the greatest possible ray tree.
- **`MaxPixels` 110 million is final** for 0.5 m on the measured computer. `MaxMemoryBytes` 2,000 MB is final since L1.
- **A turned picture returned in memory is held once** since L1: the result takes the place of the picture.
- **`ProductInfo` and `ImageGrid` of an image go through `System.Text.Json`**, with tests on a real image; the info also comes back unchanged. `SarRequest.MeasurementSeed` is text in JSON, because JavaScript rounds large numbers.
- **`PngWriter` writes 8 or 16-bit PNG files**, row by row as a sink or from an image in memory. The credits are in the text fields `Copyright` (the line to show) and `Source` (changes, licence, address, version).
- **Noise, resolution and speckle are in the code** (`ImageFinish`). It takes the rows of a wider picture (`ImagePlacement.Widened`) and shares the cores with the tracing. Time and memory for 5 x 5 km are on page 50.

## Notes for S8

**State, 2026-12-23:** the sample and the first image of the test block exist. [Page 62](62-radar-products-first-image.md) has the positions of eleven walls with the cause of every difference, the way to the look `visual/2`, and loading and imaging measured apart. Adjoining squares match, the tolerance for the graphics card is set, and the roof rule gives equal heights in every scene. What `ResolveAsync` spends its first seconds on is on page 62 as well; a warm-up is enough.

Two tests of [page 53](50-radar-products-design/53-sar-area-and-neighbours.md) need real map data and terrain, so they belong to S8 and not to S4:

- a building and a wood that lie across the edge between two images: measured on page 62 with two pairs of squares, not an automatic test
- two images across the border of the detailed terrain: done, an automatic test with made-up terrain (`SarTerrainBorderTests`)

## To verify

- **A test failure without a known cause.** On 2026-12-22, between 17:32 and 17:51, `SceneShapeTests.EachPartOfTheWorkCanBeCancelled(part: "building")` failed once in a full run of the 257 `Sar` tests on a copy of the S4 branch (at about `b3dbd51`; the exact state was not recorded).
  - Message: `InvalidRequestException : Solids: a roof height from 0 to the body's height, 0 for a flat roof, is expected.`, from `Scene.Copy(Solid)`. The numbers of the test are fixed and valid: base -1, top 10, roof 4, gabled.
  - 502 repeats of the test class alone, four at a time, did not fail. Full runs before and after passed.
  - The check depends on these numbers only. The test program brings no native library; the ray tracer and the triangulation are managed code. What remains is .NET itself, other software that loads itself into the process, or the hardware; nothing is proven.
  - The refusal now names its numbers. If it happens again, keep the whole log.
- Licence class of exported MTI plots and tracks, and of raw PPI spokes, under the ODbL.
- What ODbL sections 4.4 and 4.6 require when a public image is made from OSM buildings with estimated heights. Section 4.6(b) accepts the method of the alterations, such as an algorithm, so a published, repeatable estimate rule may be enough.

## Findings that shape the design


- **Copernicus GLO-30 is a surface model** that already includes buildings and trees. Placing full-height buildings on it counts part of their height twice. LGL DGM1 is bare ground and avoids this at the test place.
- **No usable table of reflection values per material was found.** Published figures belong to their scene, band and angle. The first images therefore use a synthetic, versioned brightness profile and claim no calibration.
- **"Slant range" alone is ambiguous.** Note 42 proposes the distance to the centre of the swath, with the swath width measured on the ground.
- **No exchange format in the first version is proposed.** The products stay neutral, and format writers are optional later additions. The ASTERIX CAT048 and CAT062 documents may not be used for commercial purposes; what that means for a writer in a freely licensed library is to be settled before one is built.
- **OSM has almost no building heights at the test place.** In the box 47.645 to 47.665 north, 9.460 to 9.500 east, 4942 buildings are mapped: 2 have `height`, 769 have only `building:levels`, 4171 have neither. Source: Overpass API, data of 2026-12-22 03:47 UTC, ways and relations tagged `building`. So most heights there will be estimates. The first version accepts this and marks them.

## For later versions

Found by the independent review, documented as known limits in `0.1.0`, and not changed in `0.2.0`:

- **Bridges at a flat angle:** `BridgeRule` limits the sine of the crossing angle to 0.2, so below about 11.5 degrees the clearance holds only for a part of the crossing. A correction changes heights and needs a new rule name, because `bridge/1` is published.
- **A building part that sticks out of a concave outline:** `ContainsPolygon` in `OsmFeatures.cs` tests corners only, so such a part can replace the whole building.
- **`SceneHeights` of a scene made by hand:** the upper bound holds up to 600 km from the origin; at 700 km it is 22 m too low.
- **Place from direction and distance:** `GroundSearch` looks for a change of sign between steps, so it can miss a place where the distance only touches the terrain, and the request is refused.
- **The same, far away:** the place from `AtSlantRange` can be some metres off, 3.6 m at 909 km with the radar 140 km up.
- **Very fine pixels and a very distant radar:** a ray of `LineTracer.RayIn` can lie 8 mm beside its line at 120 km, more than the 5 mm between lines at 1 cm pixels.
- **Two separate surfaces in one plane, seen almost along it:** `OnOneSurface` in `LineTracer.cs` joins them after the last halving if the plane passes the radar within about its height / (128 x gap in pixels). Leaving such pairs dark would open seams between surfaces that do meet. Idea, not tested: for these few pairs, one short ray straight onto the plane between the two hits; if it meets nothing, there is a gap.

Found while `0.2.0` was prepared, and documented as a known limit in it:

- **Vehicles from outside the loaded area that are left out by mistake:** `MovingVehicles.Expect` can estimate the echo some metres off in two rare cases: on ground far above the lowest ground of the area, with a vehicle about as fast as the aircraft, and with a slow aircraft only some metres above the vehicle. Calculated, not seen in an image. The first case is on [page 58](50-radar-products-design/58-climb-of-roads.md).

Found in the trial with the graphics card, not looked into:

- **Four images of 2 x 2 km at once give fewer per minute than two,** with the card and without it: 8.7 against 11.6 images per minute on the processor alone, 15.6 against 20.2 with the card ([page 65](65-radar-products-graphics-card-gain.md)).

## Pending docs update

- `docs/04-development`: how to build and test (`dotnet build`, `dotnet test --solution Xpleria.Xraypro.slnx`), the module rule `XRP0001` and the public API files. The settled place for the target framework is `Directory.Build.props`.

- `docs/`: elevation sources (GeoTIFF and XYZ tiles, one horizontal and one vertical system per source, the cache folder) and `TerrainBuilder` (coverage, gaps, water level, margins, fallback). ETRS89 is treated as WGS 84, a limit of less than about 1 m.

- `docs/`, and the cache section of the data sources design page: `ElevationTileSource` keeps an index of its folder (extent, lowest and highest height of each file) in the cache folder, and `PrepareAsync` fills it ahead of the first request; without a cache folder it is in memory only.

## Next actions

1. Research (step 1) is complete.
2. Build `Sar.Gpu`: find and fix the cause of the wrong image and the lost card, prove it in a long run on the card, then merge C2 ([page 85](50-radar-products-design/85-build-order.md#step-6-graphics-card-version)).
3. Test block, approved 2026-12-22: the lakefront block around the town hall and the K42 media centre, near 47.651 north, 9.481 east. Report the share of tagged, level-based and otherwise estimated building heights with the first image.

## Slice S7, map data

Merged into `main` from `slice/s7-map` at `0d8ff9e`: PBF map source with tiles, tag reading, `height/1`, `bridge/1`, surfaces, `GeoSceneSource`
with `GetHeightExtentAsync`, `IElevationExtentSource`, and nested water taking the outer level.

Open:

- With the real data, not run yet: whether "Obersee" lies wholly inside Lake Constance, heights by origin for the
  test block, the error of step 3 of the height rule, speed of the first sort of the extract.
- The check for outlines that cross themselves is in `Geo/Rules/Footprint.cs`. The move to `Core` waits for slice S4.
- Known limits: features across the 180 degree meridian; the parts of one multipolygon share one id; a self-crossing water outline still sets a level; two overlapping
  decks whose centre lines do not cross do not lift each other; built-up land areas are left out with a notice.

Since `slice/s7-followups`: a tagged `roof:height=0` is a flat roof, the first sort runs once for all waiting
requests, and the map data are described in `docs/03-architecture.md`.

Real-data figures: the measuring run `RealMapMeasurements` (only with `XRAYPRO_DATA` and `XRAYPRO_MEASURE`, run it
alone) is ready and has not run.

## S7b handoff

Built (CI green), not yet measured on real data: ground extremes per 1 km block of each elevation file, map summaries written by the sort (tile format 3, so tiles are sorted again once), `IPropExtentSource`, design on page 30. The measuring test prints the time for 100 x 100 km, the share the terrain files cover, and the bounds beside those of the loaded test block.

Wider than needed, on purpose: the small objects of a tile count as one box; decks are followed while their boxes meet. Not tested: a segment across the 180 degree meridian, a clearance from a mapped physical height, a damaged extremes file. Tiles with a block without strings could not be read back; fixed, and an unreadable tile is now named. A missing or damaged summary file is built from the tiles again.

## W0 handoff

`PropSource` in `World/Props/` with tests on synthetic maps; the map contract (`IMapSource`, `MapData`, `WaterBody`) moved to `Core`, as page 10 says. Start values are on page 40. Not measured on real data. Road widths are a copy of the surface rule of `Geo`.

## W1 handoff

Built in `World`: `RadarWorld`, `RadarPlatform`, `ITrajectory`, `RacetrackTrajectory`, `WaypointTrajectory`, `WorldOptions`; loops in `Flight/FlightPath.cs`, air targets in `Air/AirTargets.cs`. CI green; no change in `Core`.

- Start values are on page 40.
- Not done: ground and maritime targets (W2, W3), detection (M1). No timing measured.
- An air query flies every loop near the area; a home too far away is skipped on a rough distance. For areas over 40 degrees nothing is skipped.

## M1 handoff

Built in `Mti`: `MtiRadar`, plots, `SimulationTracks`, `ITrackSource`, profiles `mti/1`; terrain masking in `TerrainMask.cs`, from an `ISceneSource`. Start values are on page 60. Ground and maritime targets come from a hand-made source in the tests until W2 and W3. Time for a wide sector with real terrain: in the measuring test, not yet run.

## W3 handoff

Merged into `main` (`069e098`): `World/Maritime/` (`WaterNetwork`, `VesselRoute`, `MaritimeTargets`), start values on page 40.

- Tested on synthetic water (`MaritimeTests`). Measured on a lake, Malta and a made-up open sea (`MeasureMaritimeTargets`): no vessel on land, 100 km of open sea first answered in 11.2 s, turns at most 6.6 degrees per second.
- Open: the first request at Lake Constance ([page 90](50-radar-products-design/90-choices-and-risks.md)).
- The check of milestone M3 is `MilestoneM3Tests` in the World tests, on a made-up map. The first ground scan of that milestone is measured by `MeasureGroundScan`; M3 is met.

## G1 handoff

On `slice/g1-ground`, not merged: `ground/1` in `Geo/Elevation/GroundEstimator.cs`, with `CellRaster.cs`; `TerrainBuilder` and `GeoSceneSource` apply the three policies for surface models. The rule, its known limits and the measured error are on [page 35](50-radar-products-design/35-height-and-terrain-rules.md).

- `TerrainBuilder` takes the map as a new optional argument. Without a map it passes over a surface model when the ground is to be estimated.
- The bounds of `GetHeightExtentAsync` are 1 mm wider on each side: the fast conversion of heights may be off by 0.5 mm.
- Measure again with `GroundEstimateMeasurements` (only with `XRAYPRO_DATA` and `XRAYPRO_MEASURE`).
- Not done: a second place, a run across the 180 degree meridian or near a pole.

## Own map reader handoff

On `slice/own-osm-reader`: `Geo` reads and writes the PBF format itself (`Geo/Map/PbfReader.cs`, `PbfBlock.cs`, `PbfWriter.cs`, `ProtoReader.cs`, `ProtoWriter.cs`, `Adler32.cs`); `Extract.cs` turns its errors into those of the source. The packages OsmSharp and protobuf-net are gone. What is read and refused is in [the architecture](../../../docs/03-architecture.md#pbf-source-and-selection), the sources on [page 10](50-radar-products-design/10-modules-and-packages.md).

- **Compared at `ee949b0`,** the last commit with both readers: every object of three regional extracts and two small made-up ones, and 6,425 stored tiles in both directions, without a difference. The pixels of all pictures are equal.
- **Measured on 2026-12-26** on a PC shared with other work, before and after: preparing an extract of 130 MB 168 to 224 s and 95 to 157 s; first scene 18.9 and 17.5 s, the same scene again 9.8 and 8.9 s (medians of seven); greatest memory of the process with the scenes 1.5 and 1.1 GB; stored tiles 783 and 195 MB.
- **Known and left:** a damaged block within the limit of 32 MiB can take an estimated 256 MB before it is refused. Damaged dates and user names are not noticed, because they are not read. The writer refuses an object that repeats very long texts in very many tags.

## Graphics card, C1 handoff

For slice C2 of step 6 ([page 85](50-radar-products-design/85-build-order.md#step-6-graphics-card-version)):

- **Tested on 2026-12-28 at `241b838`:** CI on Windows, Linux and the emulated card. On a PC with an RTX 3080 the tests for a card, and all other tests on .NET 8 and .NET 10.
- **One test failed once on the PC:** `MaritimeTests.WithoutWaterThereAreNoVesselsAndANoticeSaysSo` on .NET 8 passed the 30 s limit for routes while other programs ran. C1 does not change that module, and it passed in every later run.
  - **Likely cause:** Windows power throttling. That run had not switched it off, but its processor time was not recorded, so this is not shown for the failure itself.
  - **Shown:** the throttling makes the tests much slower. The World tests on .NET 8, in turns: 98 and 99 s with it, 14 and 13 s without. On average 1.6 cores were busy with it, 8 to 9 without.
  - **All tests without throttling:** 206 s, none failed. The run before, with throttling and more programs beside it, was stopped unfinished after 16 minutes.
- **Not ready for use before C2:** a lost card or one without enough memory ends the image with an exception.
- **For the change list of `0.3.0`, with C2:** vehicle scenes no longer go to a user's own `IRayTracer`, and by default its failure leads to the processor instead of an exception.
- **The rule checker in CI** leaves out one comparison because of a fault in the pinned version. With a newer version that line in `tools/ci/check_vulkan_rules.sh` goes ([page 80](50-radar-products-design/80-testing.md#graphics-card)).
- **When measuring times,** ask Windows for full speed, or a process without a window is slowed down ([page 65](65-radar-products-graphics-card-gain.md#where-the-time-goes)).

## Handover, 2026-12-30

The owner paused the project after the trial on the graphics card of 2026-12-30.

**State**

- **Released:** `0.1.0`, `0.2.0` and `0.2.1`. The NuGet packages of `0.2.1` are built and checked; the owner uploads them.
- **`main`** is at `a9f3e70`, version `0.3.0-dev`. It contains slice C1 of `Sar.Gpu`, without a package. C1 has no way back to the processor and may have the same fault.
- **Accepted, merged after the upload:** `release/0.2.1-into-main` at `53e2f00`.
- **Not merged:** slice C2 on `slice/sar-gpu-fallback`, last code `eea700a`, because of the fault.

**The fault.** All events with times, code and numbers are on [page 80](50-radar-products-design/80-testing.md#checks-by-hand-for-c2).

- **Shown:** with the library, a card reported a batch as done, without any error, and nothing of its answer was there. A marker in every batch finds this, and the processor then makes the right image.
- **Not shown:** whether the driver, the card or the library is the cause. A small program without the library made 200 images without a fault.

**Next step, if the work goes on**

1. Done on 2026-12-31: the marker is in the library, with tests, so a missing answer leads to the processor's image. It does not prevent a lost card. Its cost in time is not measured, and it has not run on a real card yet.
2. Take the differences between the two trial programs away one by one: the real scene and its rays, the size of the tree, the processor's work before and beside the batches.
3. Record in that trial: the values of fences and semaphores, the order of submission, a mark by the card at the start and end of each command list, further looks for several seconds, and the alignment that the driver names for the buffer of corners and indices.
4. Try one queue instead of eight, and another version of the driver.

**Open before C2 can be merged**

- The cause, and proof of the fix on a real card.
- `RayCheck.Require` does nothing in Release builds.
- Three tests can pass by chance despite their fault: `Telling_the_images_does_not_hold_up_the_new_start` and two older ones that have to be found again.
- Cancelled entries stay in the queue until a thread takes them.
- The Orchestrator's review of the slice.
- Conflicts with `release/0.2.1-into-main`: `CHANGELOG.md`, `README.md`, and in the user guide `00-user-guide-index.md` and `80-web-backend.md`. On this page the date at the top: take the later one.
- After that the final times, the figures on pages 65 and 80, and `0.3.0`.

**Trial branches, not for merging:** `probe/batch-marker` at `2639fae` (the marker, and the trial with the library), `probe/plain-card` at `193d126` (the small program), `probe/newer-rule-checker`, `probe/software-device`, `probe/pool-hold`, `probe/second-limit`. The recordings are kept outside the repository.
