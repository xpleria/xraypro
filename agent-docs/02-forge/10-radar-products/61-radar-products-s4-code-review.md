# Code review of slice S4: findings and answers

classification: [ATTN-PUBLIC]

- **Scope:** What did the independent review of the image geometry (S4) find, which findings hold, and what is proposed for each?
- **Keywords:** review, S4, height bounds, margins, slant range, series, layers, cancellation, sink, H-01 to H-10
- **Status:** forge: active
- **Updated:** 2026-12-26
- **Sources:** two independent reviews of the code at commit `dab97f1`, one for rays, margins and series, one for loading, meshes, threads and delivery; the code at that commit; own recalculation where marked

## Result

Both reviewers ended with **"rework"**. They read the code and calculated examples; they ran no build and no test. The implementer then compared the findings with the code.

- **Confirmed:** the code does what the finding says. "Recalculated" means that the example was also calculated again.
- **Not checked:** taken over from the reviewer, not yet compared.

J-01 to J-09 and J-11 to J-20 are corrected; J-21 and J-22 need no change to the code. J-01, J-02 and J-10 were faults of the design pages, which changed first.

## Serious findings

| No. | Finding | Checked | Proposal |
| --- | --- | --- | --- |
| J-01 | **A building outside the image can be missed, with its shadow.** `SceneLoader` first asks for the heights of the image alone. If that is level ground at the reference height, the margin is 0 and the loader stops. A building of 20 m that ends 20 m in front of the near edge (radar 3,000 m high, 10 km away) throws its shadow 47 m into the image and is never loaded. The page itself prescribes this order, so the page is wrong. | Confirmed, recalculated | **Corrected,** with a test that failed before: shrink instead of grow, see below |
| J-02 | **The search from a slant range can return a farther place and give no notice.** `AreaResolver` has the same order. Example: level ground, and a valley 400 m deep at 9.9 km. The range of the place at 10,000 m is also reached at about 9,896 and 9,905 m, but only 9,976 to 10,024 m are looked at. Two crossings between two steps of the search are missed as well. | Confirmed, recalculated | **Corrected,** with a test that failed before: shrink instead of grow. The heights are asked for at 1 m, because averages over coarser cells would hide a valley. Two crossings inside one step are a stated limit |
| J-03 | **The far margin is wrong if a top is higher than the radar.** It is greatest for a top at the radar's height and falls again above it. Radar 100 m high, far edge at 505 m: 9.8 m for a top of 100 m, 0 m for one of 200 m. | Confirmed, recalculated | **Corrected,** with a test that failed before: the margin never falls with a higher top |
| J-04 | **Rays end about one degree below the horizontal,** so a top almost as high as the radar can be missed at the far edge. | Confirmed in the code; example not recalculated | **Stated as a limit,** with the notice `sar.high-top` |
| J-05 | **The distance of a hit can depend on the size of the scene.** `TracedRay.Test` limits the distance to the triangle's box, and that box is widened by the extent of the whole scene. For badly shaped triangles the distance changes by about a centimetre, and another surface can win. This breaks the promise of a series. | Confirmed in the code; example not recalculated | **Corrected,** with a test that failed before: the box in this test is widened by the triangle's own coordinates and the ray's start. The boxes of the tree stay as they are. The effect on speed is not measured yet |
| J-06 | **An exception in the caller's or sink's cancellation callback** makes `BlockRenderer` leave without waiting for its threads, and hides the first failure. | Confirmed in the code | **Corrected,** with a test that failed before: the threads are always waited for, and the first failure is kept |

**Shrink instead of grow (J-01, J-02).** Start with the widest area that can matter: from the point below the radar to the place where a top at the radar's height still appears at the far edge. Ask for its heights, calculate the margins, ask again for the smaller area, and so on. Every area on the way holds everything that matters, so the loop may stop at any round, and the refusal after 8 rounds goes away.

- **Its price:** the first question can cover 100 km. A source with an index of its tiles answers it at once. For any other source the grid is loaded today, which would be far too slow. Such a source needs a cheaper answer.
- **Rejected:** a fixed first margin, for example for tops of 500 m. It only moves the fault to higher tops.

## Other findings

| No. | Finding | Checked | Proposal |
| --- | --- | --- | --- |
| J-07 | The last pixel of an image can lose a tiny part of its energy that a larger image has (0.00002 m in the example) | Confirmed, recalculated: the ray at the edge falls short in 41 to 50 % of the lines, by up to 0.15 mm near the anchor and 1.1 mm at 10 km from it. That is 1 % of a pixel of 10 cm | **Corrected:** one more ray at each end |
| J-08 | In slant range, close to steep incidence, an interval that starts in front of the image is scaled at its middle. Its pixels can be lit with the value 0 | Confirmed in the code | **Corrected:** each pixel gets its part, divided by its own area |
| J-09 | Turned images: exactly halfway between two pixels, two images of a series can choose different states | Confirmed in the code; example not recalculated | **Corrected:** the places are calculated from pixels counted from the anchor |
| J-10 | The build order lists the exposure in the request of S4; the code has none | Confirmed | Move it to V1, where it is first used |
| J-11 | The scene that a source returns is not compared with the required terrain | Confirmed in the code | **Corrected:** refused with `DataUnavailableException` |
| J-12 | If releasing the ray scene fails, the sink may already have completed the image, or the first failure is hidden | Confirmed in the code | **Corrected:** released before `CompleteAsync`, the first failure is kept |
| J-13 | A hole of a few centimetres outside its building is not refused; its walls stand alone | Confirmed in the code | **Corrected:** a place inside each hole must lie in the outline and in no other hole |
| J-14 | A car or tree on a steep slope can stand partly above the ground (0.5 m for a car on a slope of 75 %) | Confirmed in the code; example not recalculated | **Corrected:** objects reach down to the lowest corner of the terrain cells below them |
| J-15 | Cancellation is not looked at while the surfaces are built | Confirmed in the code | **Corrected:** checked before each object and each patch |
| J-16 | An image in memory of 50,000 x 50,000 pixels fails late and with `OverflowException` | Confirmed in the code | **Corrected:** `RequestTooLargeException` before anything is loaded, with a pixel size that fits. It covers turned pictures for a sink as well, because they are made as a whole |
| J-17 | A sink that cancels in `BeginAsync` still gets rows; a failure of `AbortAsync` is swallowed silently | Confirmed in the code | **Corrected:** checked after `BeginAsync`. The second is intended, and `ISarImageSink` says so |
| J-18 | `MaxDegreeOfParallelism = int.MaxValue` overflows; one finished task per block is kept until the end | Confirmed in the code | **Corrected:** never more threads than blocks, and finished tasks are let go |
| J-19 | The list of notices given to the sink is the one in the result, so a sink could change it | Confirmed in the code | **Corrected:** the list can no longer be changed |
| J-20 | Pixels of less than a thousandth of a millimetre overflow the number of rays; coordinates of 10^38 m overflow in the triangulation | Overflow confirmed in the code | **Corrected:** pixels of 1 cm or more, coordinates within 1,000 km (start values), refused by name |
| J-21 | Two surfaces in exactly the same place: the order of the scene's list decides | Confirmed; the page makes the order the source's duty | No change to the code; a test of the source in S7 |
| J-22 | An interval narrower than a billionth of a column goes wholly into one pixel | Confirmed in the code | No change: the error is far below the promise |

**Found while correcting:** the loaded area was taken from points along its edges. Between them a parallel of latitude bends, so an area 100 km wide could be up to 15 m too narrow (3 cm for one of 4 km). Its true extremes are searched for now.

**Tests:** the review names four gaps, all closed now. The test for bounds that are too wide starts with bounds that are not 0, so it cannot show J-01. The mast tests cannot show J-05; the tracer has its own test for it now. Simultaneous requests were tested with one imager each; now they share one. Two tests depended on waiting times; now they wait for signals.

## Do the tests notice the faults?

The tests for J-07 to J-20 were written together with the corrections, so nobody had seen them fail. Afterwards each correction was undone alone in a copy of the code, and all tests of `Sar` ran.

- **Noticed at once:** J-08, J-11 to J-14, J-16, J-17, J-19, J-20, the threads of J-18, the buildings of J-15, the curved edge of the loaded area (new test), and both tests that no longer depend on waiting times.
- **Not noticed, tests replaced:**
  - J-07: the scene had room above and below, so its rays reached beyond the edge anyway. The new test uses level ground without margins.
  - J-09: at the chosen angles no pixel lay exactly between two others. The new test turns the picture by 45 degrees against the view and counts such pixels first.
  - J-15: only buildings were tested. Bridges, objects and patches are now as well.
- With the new tests, undoing any of these is noticed.
- **Without a test:** that finished tasks are let go (part of J-18). Only a little memory depends on it.

## Second look

A second look at the corrections was made by reviewers of the **implementer's own model family**. It did not replace an independent judgement; that came with the review of all modules, finished on 2026-12-26 ([progress](30-radar-products-progress.md#built-but-unverified)). The reviewers of the second look read the code and calculated examples, and ran no tests. J-01 to J-09 and J-11 to J-20 hold, except J-16. The four gaps in the tests count as closed. The implementer compared the points below with the code. **All are corrected;** for each one a test failed on the code before the correction.

| No. | Finding | Checked | Correction |
| --- | --- | --- | --- |
| J-23 | **J-16 holds only in part.** The grid of materials covers the whole loaded terrain with cells of the size of a pixel and counts them in `int`. An image of 1,000 x 1,000 m is told that pixels of 0.02158 m fit, but with a terrain 1,001 m wide the grid overflows with `OverflowException`. Small pixels with wide margins fail as well: at 1 cm from a terrain side of 463 m on, at 10 cm from 4.6 km on | Confirmed, recalculated | The grid is stored as squares of any size with one material each, down to tiles of 16 x 16 cells. The cells are the same as before; a test compares every cell with a direct calculation. Numbers of cells are 64-bit, and the grid states its size in bytes |
| J-24 | Across the 180th meridian the width of the loaded area comes out negative. The loop then asks up to 8 times, or stops early while the area is still large. The picture stays right | Confirmed in the code | The width is calculated across the meridian |
| J-25 | The search from a slant range reads the terrain in steps of a thousandth of the stretch, 1 m at least. Bounds that are too wide make the stretch longer and the step coarser, so a narrow valley can be missed without a notice | Confirmed in the code; example not recalculated | A step above 10 m gives the notice `sar.range-coarse`; page 55 states the limit |
| J-26 | A hole of a few centimetres that lies across the outline and has two corners exactly on it can be accepted. Its area is at most about 0.01 m² | Confirmed, recalculated | Every corner and the middle of every side of a hole are checked, with 1 mm of tolerance |
| J-27 | The notice `sar.high-top` gives the height in the plane of the anchor, not above sea level; far from the anchor that is too low | Confirmed in the code | The number is left out |
| J-28 | The limit of 1,000 km for coordinates applies to outlines only, not to bridges and the sizes of objects | Confirmed in the code; effect not examined | The same limit there, and for the heights of buildings |

**J-23 was looked at again** by the reviewer who had asked for the change, and accepted. A copy of the old and the new method gave the same material in 17.1 million cells of 13,532 random scenes. Two remarks stay open, both minor:

- **A malformed hole** that touches itself and reaches beyond its outline can now colour a few cells outside the outline. The old code drew only between the southern and northern end of the outline. Outlines and holes that are in order are not affected.
- **Very small pixels with many outlines** can still need gigabytes. `MaxMemoryBytes` will refuse that (S5).

`MaxPixels` and `MaxMemoryBytes` of [page 70](50-radar-products-design/70-backend-use.md) are not in the code yet. Slice S5 adds them.

## The corrections H-01 to H-10

Rows of the [design review](60-radar-products-design-review.md), as the reviewers judge them:

- **H-01, partly met.** Calls are limited and cancellation is checked between them. The lists keep more memory than page 50 states: 17.9 instead of 15.7 MB per thread. Recalculated from the types; page 50 is corrected.
- **H-02, partly met.** The two steps towards the radar are right and tested. J-03 and J-04 concern the far side.
- **H-03, H-07, H-09:** not part of S4. The corrected rules are right.
- **H-04, partly met:** J-12 and J-17.
- **H-05, partly met:** J-11.
- **H-06, met,** apart from J-19.
- **H-08, partly met.** The halving is right; the nearest place is not guaranteed (J-02).
- **H-10, met** for the part in S4.

## The fixed layers

The reviewers found no fault in the layers themselves: no gap at a limit, also with a negative reference height and with the radar inside a layer. The overlap stays at 0.09998 m or more in the examples. **The promise of identical bits did not hold in every case,** because of J-05 (corrected) and, for turned images, J-09 (corrected).
