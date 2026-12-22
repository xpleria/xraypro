# Design review: findings and rulings

classification: [ATTN-PUBLIC]

- **Scope:** What did the independent review of the design find, and what has to change before approval?
- **Keywords:** review, findings, rulings, approval, corrections, coverage, series, trips, contracts, build order
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** two independent reviews of the design at commit `6e9368c` (S1 to S15 for SAR, A1 to A22 for everything else); the design pages at that commit; [requirements](../../../docs/02-requirements.md); own recalculation of the figures marked "recalculated"

## Result

Both reviewers ended with "rework". The Orchestrator checked their findings against the pages. **Ruling: approve after fixes.** Module structure, ray tracing into the image, the world as a function and the series stay. The rules and contracts below change on the pages; none needs code.

- **Before approval:** F-01 to F-25.
- **In the named slice:** G-01 to G-08. The page only has to state the rule or the check.
- **Not accepted:** N-01 to N-10, with reasons.

The lead engineer fills in "Resolved" with page and section, or objects with a reason.

## Fix before approval

### SAR

| No. | From | Finding | Required | Resolved |
| --- | --- | --- | --- | --- |
| F-01 | S1, S3, own check | Flat ground has a hit every 0.25 m, exactly the half-pixel threshold. So **every** slope facing away is halved: 0.5 degrees doubles the rays, 10 degrees costs 4 times, 14 degrees 8 times (recalculated). "15 percent more, at edges only" is wrong for real terrain, and with it the cost table | A threshold with room above the flat spacing, or another rule; a cost estimate for rolling terrain. Keep the slope test | Limit raised to one pixel, twice the flat spacing; slopes up to 8.2 degrees cost nothing extra in the example, 14 degrees 4 times. Cost for flat, rolling and steep ground. Page 50, "Coverage" and "Rays and time" |
| F-02 | S1 | The rule cannot see an obstacle that is narrower than the ray spacing | State the smallest object that is found for certain, and what happens below it (masts, thin walls) | Page 50, "The smallest object that is found" |
| F-03 | S3 | The limits check an expected cost, but halving, margins and reflections can exceed it | Separate expected from greatest cost; enforce the limit while rendering too; count mask, margins and scene in the memory figure | Expected cost, repeated with real slopes; greatest cost is counted by `MaxRays`, not predicted, because a limit on it would refuse nearly everything. Memory table with mask, margins and scene. Page 50, "Expected and greatest cost" and "Memory" |
| F-04 | S2 | The near margin is too short if the beam angle is taken at the box: 66.67 m against 67.11 m (recalculated). The page does not say where the angle is taken | Take it at the receiving edge, with the lowest ground there | Angle at the near edge of the area, lowest ground. Page 50, "Margins around the area" |
| F-05 | S2 | The dark strip is 73.10 m only if the box is at least 6 m deep. At 2 m depth its lit front wall fills part of it, leaving 69.11 m (recalculated) | Give the box a depth of 20 m in the test; speckle, resolution filter and double reflection off | Box 20 m deep, effects off, second test at 2 m depth. Page 80, "Shadow of one box" |
| F-06 | S5 | `cos^60` has an even exponent, so an echo leaving in the opposite direction counts in full (recalculated: 1.0 at 180 degrees) | Zero for angles of 90 degrees and more, with a test | max(0, cos δ). Page 55, brightness rule; test on page 80 |
| F-07 | S7 | Page 55 defines *H* above the reference plane and then subtracts *z₀* again | One definition | *H* and *z₀* both above the same datum. Page 55, "Ground range on the curved Earth" |
| F-08 | S7 | A roof can be nearer than the reference height. At 10 degrees from the vertical, 1,000 m up, a 20 m roof lies at 995.74 m (recalculated), and the ground-range root is negative | A rule for such hits, with a test | Such hits are left out, and an interval is cut there. Same section; test on page 80 |
| F-09 | S7, A2 | The slant-range repetition can swing between two places and then returns a place that does not have the requested range | Solve along the centre direction with a bracket; state which solution counts if there are several; refuse if the remaining error exceeds a stated tolerance | Page 55, "From a slant range to a place": enclosed, nearest solution with a notice, refused above 0.1 m |
| F-10 | S8, own check | Inside a series the flat reference plane lies up to 14.4 m above the Earth's surface at the far corner of a 5 km square, 7.9 m at 10 km. In the box example that shifts ground by 4.3 m and 2.4 m (recalculated), so the image is no longer exact on a map | Follow the curvature in the ground-range conversion, or lower the limit so that the error stays below a stated bound. Say whether the limit counts to the centre or the farthest corner | The conversion follows the curvature; the flat plane is dropped. The limit is now 14 km to the farthest corner and comes from `float` precision. Page 55, "Ground range on the curved Earth"; page 53, series |
| F-11 | A2 | The centre moves by up to half a pixel, although the requested point is the image centre | Without a series: no shift. In a series: a shift of at most half a pixel is accepted and reported | Page 53, placement: exact without a series, at most half a pixel and reported within one |
| F-12 | S11 | Mask and dark areas have no rule when a picture is turned; four corners do not describe a slant-range image | Rules for the mask and for pixels without data; for slant range, the pixel-to-ground conversion comes from `ImageGrid`, and the corners are named as those of the ground area | Page 53, "Orientation" (mask, dark areas, border) and corners of a slant-range image |
| F-13 | S14, A2 | A given slant range could be refused as impossible although the point wins. The polygon form has no orientation in the API although page 50 promises it. A series can be given twice, to `ResolveAsync` and to `SarRequest`. Position and request time come separately, so a picture could mix two moments | Precedence before validation; orientation for polygons; one place for the series; time belongs to the resolved area | Precedence before checking; polygon is part of `SarInputs`, with orientation; series and time only in `SarArea`. Pages 53, 50 and 20 |
| F-14 | S9 | The table on page 57 means horizontal speed; along the line of sight, 10 m/s gives 1,044.03 m (recalculated). The braking vehicle also smears across the range, by about 20 m on the ground | Name the speed component; add the second smear; say how the width is measured | Page 57, table: horizontal speed named, smear in both directions, how it is measured |
| F-15 | S10 | The search area reaches along the path only. A vehicle at 36 m/s also moves 670 m towards the radar (recalculated), so vehicles beyond the far edge can appear inside. The length along the path is 3.9 km, not 3.8 km | Search area in both directions, with a test for entry from the far side | Page 57, "Search area", in both directions; test on page 80 |
| F-16 | S10, S13 | Not stated: which moments of the exposure belong to an image line, that hiding is judged from the line's own station, and that the pulse rate is taken as high enough for every speed | State all three as model assumptions and limits | Page 57, model assumptions and limits |
| F-17 | S13 | Page 90 says that slice S4 checks the preparation for moving vehicles. The done-check of S4 does not | Add the check: a contribution with a weight and a foreign target line, in a streamed image | Page 57, preparation; page 85, slice S4; test on page 80 |
| F-25 | Interface check against graphics-card technologies | `IRayTracer` and `IRayScene` keep their signatures, but the contract is not written: surface identity, miss and `AnyHit`, rays, ties, memory, concurrent use and disposal, failure of a card, two scenes | Write the contract before approval; the transfer time is payload only | Page 50, "Contract". All proposals taken over. Added: exclusive distance limits, a `Name` for the product's metadata, contract tests in S2. From note 44: memory untouched after completion, batch size as advice. A stream with rows already out is broken off |

### Data, simulation, other products

| No. | From | Finding | Required | Resolved |
| --- | --- | --- | --- | --- |
| F-18 | A3 | "Cannot be constructed" is not true for a public record: `with` can put a surface model under existing buildings, and a list can be changed from outside | Checked creation for `Scene`, `Scan` and `SarArea`; copied or immutable lists | Page 20, "Checked once, then unchangeable" |
| F-19 | A4 | `ITargetSource` returns only targets. Credits and notices such as `roads.unavailable` have no way into the product, although page 30 requires the OSM credit on MTI tracks. `IPlatformSource` and `IPropSource` are named but not defined | A result type with credits and notices for targets and props; define both interfaces | `SourceResult<T>` with credits and notices; all three interfaces defined. Page 20, "Targets" |
| F-20 | A6 | Gaps in the height rule: a garage above 30 m² has no row; `roof:height` without `roof:shape` is ignored; a tagged roof height is cut to half the building; walls of raised parts reach the ground | A table without gaps; tagged values win and are limited only by the total height; raised parts keep their underside | Page 35, step 3, "Raised parts" and "Roof"; four more worked examples |
| F-21 | A7 | **One parabola between two equal ends peaks in the middle**, not at an off-centre crossing: at a quarter of a 60 m bridge, the example would rise to 406.0 m in the middle (recalculated). Several crossings have no rule. A mapped bridge height is not used. The road widths give only the two ends of the table. `man_made=windmill` is missing | A deck shape that meets every clearance; mapped values first; the full width table; windmills | Taut line over all supports, mapped values first, full width table, windmills. Page 35, "Bridges", "Roads and surfaces" and "Wind turbines and windmills" |
| F-22 | S12, A8, A9 | Rules still depend on what is loaded, or fail: filled margins; a water body without a valid shore cell; `ground/1` keeps the surface height if no open cell is found, and a building on it is then counted twice | Fill margins from the source, not from the loaded part; a rule for each failure; an unresolved cell is "no data" or takes a wider fixed tile, never the surface height | Page 35, "Elevation coverage, gaps and water" and "Ground from a surface model" |
| F-23 | A10 | **Trips can jump.** "If the route is too long, a nearer destination is drawn" changes A(k+1), while the next trip still starts at the old one. One-way streets can also make a point unreachable | End points that both periods calculate alike and that are always reachable; a test across the period border in both query orders | Points only from a set that is reachable from and to a home point within a share of the period; nothing is redrawn. Page 40, "numbered trips"; test on page 80 |
| F-24 | A21 | The build order does not work as written. S8 needs trees and parked cars, which W3 makes later. P1 needs the surface model of G1. D1 needs "all of step 4", itself included. Shared files have no owner | Move the props slice before S8; name the dependencies; name one owner for solution, package and API files | Props are slice W0 before S8; dependencies named; the lead engineer owns the shared files. Page 85 |

## Fix in the named slice

| No. | From | Slice | Rule or check to add | Resolved |
| --- | --- | --- | --- | --- |
| G-01 | S4 | S4 | Spread energy by the overlap with each pixel; define the pixel's ground area for slant-range images; limit the values of a custom profile so that the 64-bit sum cannot overflow | Page 55 (overlap, pixel area, limits of a profile); page 85, S4 |
| G-02 | S6 | S5 | Name the finite filter kernel. Test the correlation of that kernel, not of the continuous curve (0.539 against 0.540 at 1.5 pixels, 0.199 against 0.25 at 1 pixel; the reviewer's figures) | Page 55, speckle: weights and correlation of the finite filter, recalculated and confirmed; page 85, S5 |
| G-03 | S12 | S4 | The reversed-order test starts from a series given beforehand; otherwise the first request sets another geometry | Page 53, tests; page 85, S4 |
| G-04 | A12, A15 | S3 | The region cuts by distance on the ground and is applied per sample, not turned into a slant range (10 km on the ground is 11.18 km slant at 5 km height, recalculated). The elevation limit of 90 degrees applies to the sector's edges, not to its opening | Page 40, "What the region limits"; page 20, input table; page 85, S3 |
| G-05 | A14 | M1 | The smallest speed applies to approaching **and** receding targets, with the radar's own motion removed. A target without a plot can still have a simulation track; the tests say so | Page 60, "MTI"; tests on page 80; page 85, M1 |
| G-06 | A15, A16 | E1, P1 | A rule for blocks with some invalid samples. PPI weights each piece by its area, so finer steps do not change the brightness | Page 60, "Common shape" and "PPI"; page 85, E1 and P1 |
| G-07 | A17, A18 | L1, E1, P1 | The sink's steps with start, end and abort, with placement and credits available before the first row; a limit on blocks in total, not only spokes; 64-bit numbers as text in JSON | Page 50, `ISarImageSink`; page 60, limits; page 20, JSON; page 85, L1, E1 and D1 (the JSON check is in D1, where a page reads it) |
| G-08 | A11, A13, A19, A20 | W2, R1 | A time limit for the first scan that triggers the shared routes; one rule for decisions at a threshold across systems (pages 40 and 80 disagree); a dataset link in the credits; third-party notices with the release | Page 40, time limit and threshold rule, same rule on page 80; page 30, `DatasetUrl`; page 85, W2 and R1 |

## Not accepted

| No. | From | Objection | Reason |
| --- | --- | --- | --- |
| N-01 | S4 | Sums change with the splitting because of rounding and the area formula | The rounding unit is 2^-32, about 96 dB below 1 and far below the noise floor of −25 dB. The area example uses one interval 40 m wide; real ones are below a metre |
| N-02 | S5 | Finding a double reflection only from the steeper surface may miss it | A valid path must be visible from both ends, so the start at the steeper surface finds it. The middle between the hits is a published approximation; state it as one |
| N-03 | S8 | Distance and incidence change across a series | True and intended: the same point is seen from the same place in every image |
| N-04 | S10 | Pulse rate and Doppler folding must be modelled | Beyond "correct geometry with simplified reflections". Stated as a limit (F-16) |
| N-05 | A1 | The direction reference must also be given for a point or polygon | No direction is given there, so there is nothing to refer to. Checking the values of `Scan` is part of F-18 |
| N-06 | A5 | An aircraft changes height with the vertical datum | The datum is named in the result, and the difference is small against flight altitudes. PPI over 50 km must not claim the 16 km limit for `float` coordinates; correct that sentence |
| N-07 | A7, A10 | Estimated bridge heights; heading jumps at a junction | The first is question 3 for the approver. The second is an accepted simplification |
| N-08 | A9, S12 | Different terrain sources in two free requests break the content rule | Building heights, trees and cars stay the same; only the ground below differs, and a notice says so. Named to the approver as a known limit |
| N-09 | A13 | Sharing one `ValueTask` between waiting requests | An implementation detail for the code review of S6 |
| N-10 | A19 | The ODbL class of exports must be settled now | Already listed as open, with a duty to answer or name it before release |

**Wording duties in these rows, done:** rounding figure and middle of the hits as an approximation (N-01, N-02, page 55); change across a series (N-03, page 53); pulse rate (N-04, page 57); checks of `Scan` (N-05, page 20); datum and the `float` limit for PPI (N-06, page 20); different terrain sources as a known limit (N-08, page 90).

## Second check

Two independent reviewers checked the corrections at commit `429ca3a`, and the Orchestrator recalculated the figures in dispute. Both reviewers ended with "rework" again. **Ruling: approve after H-01 to H-10.** The corrections of F-01 to F-25 stand, except for what the rows below name. The cost table, the way there and back on the curved Earth, and the filter correlation were recalculated and agree. No third full review follows: the Orchestrator checks the ten rows against the pages.

### Fix before approval

| No. | About | Finding | Required | Resolved |
| --- | --- | --- | --- | --- |
| H-01 | F-03, page 50 | The memory table leaves out the rays and hits. With a whole block in one batch, 5 x 5 km at 0.5 m has 2.56 million first rays per block: 123 MB, and 983 MB for 8 blocks, against 426 MB for the whole streamed image (recalculated, block of 64 pixel rows with 2 lines each) | A greatest batch size per block, its memory in the table, also for the rounds of halving. Cancellation within 250 ms must fit that size | Page 50, "The ray-tracing interface" (batches of at most 32,768 rays, waiting lists of at most 3.5 batches), "Memory" and cancellation; tests on page 80 |
| H-02 | F-04, page 50 | The near margin covers shadows only. Ground in front of the area that lies lower than *z₀* appears **farther** away and so inside the area. With 20 m of drop: 6 m in the example, 35 m at 30 degrees from the vertical, 130 m at 10 degrees; the page's rule gives 11.5 m and 3.5 m for the last two (recalculated) | The larger of both margins, with a test | Page 50, "Margins around the area"; test on page 80 |
| H-03 | F-15, page 57 | *k = v_max / V* reaches 1.8 at the permitted 20 m/s, and the root has no value. The cut at half the slant range is named but gives no bound | The smaller of the present bound and the one from the cut: far edge *√((4Y² + H²) / 3)*, along the path half the slant range there. For the example 11,676 m and 6,028 m; 400,000 random vehicles at each of six flight speeds stayed inside (recalculated) | Page 57, "Search area": the smaller of both bounds; recalculated; test on page 80 |
| H-04 | F-25, G-07, page 50 | Falling back is allowed until the first row, but `BeginAsync` may already have written a file header. Not stated: what happens if the sink itself fails, and how long it may use the row memory | `BeginAsync` is called once, right before the first row; a restart comes before it. A failing or cancelled sink; row memory valid until the call's task completes | Page 50, "Failure and fall back" and "Public API"; test on page 80 |
| H-05 | F-22, pages 20 and 35 | `SceneRequest` has one area, but coverage counts only in the requested one while more is loaded. `GetTerrainAsync` returns a bare grid, although `ResolveAsync` must pass on source, version, credits and notices | Requested and loaded area as two values. The border for turning and for the resolution filter belongs to the requested one. A terrain result that names source and version and carries credits and notices; rendering uses the same source | Page 20, "The scene" (`SceneRequest`, `SceneFootprint`, `TerrainResult`, `TerrainOrigin`); page 35, coverage; page 53; tests on page 80 |
| H-06 | F-18, F-19, page 20 | Notices and seeds of the props have no way from `IPropSource` through the `Scene` into the product. Immutability is stated for the outer lists only | Both in the scene's report; nested geometry and the report are immutable as well | Page 20, `SceneReport`, "From the scene into the product" and "Checked once, then unchangeable"; tests on page 80 |
| H-07 | F-24, page 85 | `0.1.0` requires every known-answer test, among them those for moving vehicles, which are built after `0.1.0` | Tests of the slices up to R1; the others belong to M6 and M7 | Page 85, "Version 0.1.0 is finished when", point 2, and milestone M6 |
| H-08 | F-09, page 55 | At a step in the terrain the halving in step 2 never reaches 0.01 m. "Nearest to the radar" does not decide between places at the same slant range | Also end at a smallest step; the smallest distance **on the ground** counts | Page 55, "From a slant range to a place", steps 2 and 3 |
| H-09 | F-23, page 40 | The bound of *2q* holds for the fastest route, but the table says "shortest path". The period is an option, and one of 60 s would need 68 s (recalculated) | Fastest route by travel time; a check of the options, 100 s being the least for ground targets with the start values | Page 40, "numbered trips": fastest route, check of the options; 100 s and 300 s recalculated; test on page 80 |
| H-10 | F-24, page 85 | Done-checks need things from later slices: S4 tests a streamed image, but streaming is L1; W0 needs a prop source before `RadarWorld` exists; the scan measured in W2 is an MTI scan | A simple sink in S4, limits and waiting line in L1; name the class that W0 delivers; W2 measures the target query, or needs M1 | Page 85, S4, L1, W0 and W2; page 40, "Props" (`PropSource`). M3 measures the whole scan |

### State in the named slice

| No. | Slice | Rule or check to add | Resolved |
| --- | --- | --- | --- |
| J-01 | S2 | Which diagonal divides a terrain cell, and the order of the corners for `U` and `V`. A failed call throws `RayTracerException`, not a cancellation | Page 50, "Contract"; page 85, S2 |
| J-02 | S4 | `ImageGrid` there and back on a line 10 km beside the anchor, within 1 mm. An interval of width 0 goes into one pixel. In a slant-range image the requested point is not the middle column | Page 55, "Energy of an interval"; page 53, "The point is the exact centre"; page 85, S4 |
| J-03 | S4 | "At least half a pixel deep" finds an object on level ground only; on a slope facing away the hits lie further apart. The height rule holds everywhere | Page 50, "The smallest object that is found"; page 85, S4 |
| J-04 | S7 | A tagged height below an underside that comes from `building:min_level`. A roof tag wins over "flat roof" in the type table. Over a lower bridge, the highest point within the crossing counts. The line of the deck when its height is mapped | Page 35, step 1, "Roof" and "Bridges"; page 85, S7. Added: the underside is then the height minus one floor |
| J-05 | E1, P1 | Blocks are limited before memory is taken, states included (up to 30 MB). PPI judges validity by area, not by number of samples. Beams pointing far up end before the region's edge; say so. The advice in the error names beam or block, not pixel spacing | Page 60, "From sector to spokes"; page 40, "What the region limits"; page 70, "Errors"; page 85, E1 and P1 |
| J-06 | M1, W2 | The test at 5 m/s runs in ground mode with certain detection. "The same point" at a period border has a tolerance | Page 80, MTI rows and "Repeatability and concurrency" (1 mm); page 85, M1 |
| J-07 | S6, D1 | The library's own readers always fill `DatasetUrl`. Name the serialiser for which numbers as text are promised | Page 30, `DatasetUrl`; page 20, JSON; page 85, S6 and D1 |

### Not accepted

| No. | Objection | Reason |
| --- | --- | --- |
| N-11 | `ground/1` counts a roof twice, because the estimate is cut to the surface height | The surface is never below the ground, so the cut can only bring the estimate closer to the ground. Without it a building would stand higher still. Only the sentence "It never keeps the surface height" is too strong: it means cells without an estimate |
| N-12 | Margins can lead beyond 16 km from the anchor | Then `float` resolves 2 mm instead of 1 mm, which does no harm. Correct the figure |
| N-13 | The search for the slant range can miss two solutions within one terrain step | The enclosing ends still guarantee a correct place; only the count in the notice may be too low |
| N-14 | The cost table does not say what shadowed slopes cost | They count as one part; the recalculation with that gives the same factors |
| N-15 | The refusals on page 50 could still apply to ignored inputs | Page 53 states the order: choose the way, then check only its values |
| N-16 | The largest sum on page 55 is an example, not a bound | It leaves a factor of 100. A test for overflow is in S4 |

### Comparison with the pages

The Orchestrator compared H-01 to H-10 and J-01 to J-07 with the pages at commit `b10075d`. All are corrected. The limit of 3.5 batches, the memory per block and the shortest periods were worked through again and agree. The two reviewers have not seen these last corrections. **The design was approved on 2026-12-22**, on the condition that the independent reviewer checks the code of slice S4 against rows H-01 to H-10.

## For the approver

**The graphics-card version (S15, A22): decided.** It belongs to "finished" but not to version `0.1.0`. The order is `0.1.0`, moving vehicles in SAR, graphics-card version. Page 85 has slices C1 and C2, milestone M7 and separate criteria for both.
