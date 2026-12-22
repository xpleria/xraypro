# Testing

classification: [ATTN-PUBLIC]

- **Scope:** How is correctness shown, and with which known answers?
- **Keywords:** tests, known answers, shadow length, repeatability, concurrency, property tests, reference scene, performance, CI, Windows, Linux
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [requirements](../../../../docs/02-requirements.md); arithmetic on this page; Random123 test vectors, linked in place, read 2026-12-22

Proposed.

## Rules

- Tests use small synthetic data only. No map or elevation extract is committed.
- Expected values come from geometry or a published source, never from the program's own earlier output.
- Each guard test includes a case that must fail, so it is known to be able to.
- No stored reference images compared bit by bit: they would differ between operating systems (see [40-simulation.md](40-simulation.md)) and say nothing about correctness.
- Every push runs the build and all tests on Windows and Linux. Real data and long runs are separate and local.

## Known answers

### Shadow of one box

Flat ground, radar at height *H* = 3,000 m. A box *h* = 20 m high, whose far edge lies *d* = 10,000 m from the point below the radar.

| Quantity | Formula | Value |
| --- | --- | --- |
| Shadow length on the ground behind the box | h · d / (H − h) | 67.11 m |
| End of the shadow, from the point below the radar | d + shadow length | 10,067.11 m |
| Where the far roof edge appears on the ground scale | √(d² + (H − h)² − H²) | 9,994.02 m |
| Length of the dark strip in the image | difference of the last two | 73.10 m |

**The dark strip is longer than the shadow.** The far roof edge is nearer to the radar than the ground beneath it, so it appears 5.98 m closer, and nothing fills the gap. A test that expects 67.11 m in the image would reject a correct program. So there are two tests: the ray tracer must find 67.11 m of hidden ground, and the image must show 73.10 m. Tolerance: one pixel at each end.

The scene is flat by construction, so Earth curvature plays no part. The box stands parallel to the flight path, so *d* is the same for every image line that crosses it.

### Further cases

| Area | Case | Expected |
| --- | --- | --- |
| SAR | The same box seen from north, east, south, west | The shadow points away from the radar each time |
| SAR | Box height 0 | No shadow |
| SAR | Box just outside the area, on the radar's side | Its shadow reaches into the image; without the margin it would not |
| SAR | Worked examples of the geometry note | Added in part B |
| Ray tracer | Random scenes, search tree against testing every triangle | The same hits |
| Ray tracer | Rays aimed at shared edges and corners | No ray passes through |
| Ray tracer | Height field against the same terrain as triangles | Equal distances within tolerance |
| Geodesy | Published reference points; there and back | Within 1 mm |
| Geodesy | Radar at 100 km | 785 m below the tangent plane, within 1 m |
| Elevation | Building placed on a surface model | Refused |
| Elevation | Synthetic town: known ground plus boxes, given as a surface model | Estimated ground within a stated error; roofs not raised twice |
| Elevation | Two grids with different vertical datums combined | Refused |
| Heights | Building with a tag, a level count, neither, or an additional source | The right value and origin each time; a tag is never overridden |
| Request inputs | Each input for each product; sector across north | As the table in [20-shared-types.md](20-shared-types.md) says |
| PPI | Flat ground with one wall | Echo at the wall, nothing in the hidden stretch behind it |
| Weather | One uniform rain cell | Echo only inside; values from 0 to 1023 |
| MTI | All three target types in one sector | A request returns its own type only |
| MTI | Target moving across the line of sight; target behind a hill | Not detected |
| Random numbers | The three [published vectors](https://github.com/DEShawResearch/random123/blob/main/tests/kat_vectors) for Philox 4x32-10 | Exact match |

## Repeatability and concurrency

- The same request with 1, 2 and all cores, and with other block sizes: identical bits.
- A hundred mixed requests, one after another, shuffled, and all at once: identical results.
- Two aircraft with overlapping regions: the same targets, identities and positions in the overlap.
- Adding, moving and removing a second aircraft: the first one's results stay the same.
- A target's position over a long period, sampled finely: no jump larger than its speed allows, also where two trips join.
- One of two waiting requests is cancelled: the other still gets its data.
- Cancelling at random moments: work stops within the target time and memory is released.

## Statistics

Random models are tested with fixed seeds and enough samples, against bounds derived from the model: detection rate, measurement error, and speckle mean and variance. Fixed seeds keep the tests stable from run to run.

## Credits

- A test walks through all public result types and fails if one does not implement `IRadarProduct`.
- A product made from two sources carries both credits.
- Resampled elevation data carry the publisher's text for changed data and a change note.
- The exported types contain no `FeatureId`, checked over all public product types.
- A written PNG file, read back by an independent reader in the test, contains the attribution text.

## Structure

- Project references between modules match the module map.
- Each product module has a test that works without `Geo` and `World`.
- Changes to the public API show up as a changed file in review.

## Performance

Measured with BenchmarkDotNet on a named machine, never as a pass or fail in the shared CI, whose machines vary. Recorded per slice: tree building time, rays per second by scene, seconds per image, peak memory, and time for an MTI scan with a cold and a warm cache.

The first slice of the ray tracer replaces the assumed 1 million rays per second and core in [50-sar-pipeline.md](50-sar-pipeline.md) with a measurement. The size limits are set from that.

## Left for part B

- Worked examples from the geometry note as test cases.
- Checks on the appearance of the real test block (the lakefront around the town hall and the K42 media centre), with the approver's judgement as the last word.
- Tolerances between Windows and Linux, from the first measured differences.
