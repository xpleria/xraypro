# Testing

classification: [ATTN-PUBLIC]

- **Scope:** How is correctness shown, and with which known answers?
- **Keywords:** tests, known answers, shadow length, repeatability, concurrency, property tests, reference scene, performance, CI, Windows, Linux
- **Status:** forge: active
- **Updated:** 2026-12-31
- **Sources:** [requirements](../../../../docs/02-requirements.md); arithmetic on this page; Random123 test vectors, linked in place, read 2026-12-22

Approved on 2026-12-22.

## Rules

- Tests use small synthetic data only. No map or elevation extract is committed.
- Expected values come from geometry or a published source, never from the program's own earlier output.
- Each guard test includes a case that must fail, so it is known to be able to.
- No stored reference images compared bit by bit: they would differ between operating systems (see [40-simulation.md](40-simulation.md)) and say nothing about correctness.
- Every push runs the build and all tests on Windows and Linux. Long runs are separate and local. Real data run locally, or on GitHub's machines with the workflow `Real data`, which is started by hand.

## Known answers

### Shadow of one box

Flat ground, radar at height *H* = 3,000 m. A box *h* = 20 m high and **20 m deep**, whose far edge lies *d* = 10,000 m from the point below the radar.

| Quantity | Formula | Value |
| --- | --- | --- |
| Shadow length on the ground behind the box | h · d / (H − h) | 67.11 m |
| End of the shadow, from the point below the radar | d + shadow length | 10,067.11 m |
| Where the far roof edge appears on the ground scale | √(d² + (H − h)² − H²) | 9,994.02 m |
| Length of the dark strip in the image | difference of the last two | 73.10 m |

**The dark strip is longer than the shadow.** The far roof edge is nearer to the radar than the ground beneath it, so it appears 5.98 m closer, and nothing fills the gap. A test that expects 67.11 m in the image would reject a correct program. So there are two tests: the ray tracer must find 67.11 m of hidden ground, and the image must show 73.10 m. Tolerance: one pixel at each end.

Speckle, resolution filter and double reflection are off. **The depth matters:** the box must be at least 6 m deep. The foot of a thinner one lies so near that its lit front wall fills part of the dark strip; at 2 m depth 69.11 m remain. That is a second test.

The scene is flat by construction, so Earth curvature plays no part. The box stands parallel to the flight path, so *d* is the same for every image line that crosses it.

### Further cases

| Area | Case | Expected |
| --- | --- | --- |
| SAR | The same box seen from north, east, south, west | The shadow points away from the radar each time |
| SAR | Box whose top is level with the ground around it | No shadow. A scene refuses a building whose top is not above its base, so the base of the box lies 1 m below the ground |
| SAR | Box just outside the area, on the radar's side | Its shadow reaches into the image; without the margin it would not |
| SAR | Level ground at the reference height, radar 3,000 m high and 10 km away, a building of 20 m that ends 20 m in front of the near edge | It is loaded, and its shadow reaches 47 m into the image |
| SAR | Slant range to level ground, with a valley 400 m deep in front of the place | The nearest place counts, with the notice `sar.range-ambiguous` |
| SAR | Far margin with a top higher than the radar | As large as for a top at the radar's height, not 0 |
| SAR | Slope falling away from the radar at 14 degrees, lit at 2.7 degrees, 0.5 m pixels, no box | No shadow pixel. The same test with a fixed 2 x 2 rays and no halving must fail |
| SAR | Gentle slope falling away at 5 degrees; at 14 degrees | As many first rays as on flat ground; 4 times as many |
| SAR | Wall 0.1 m thick and 1 m high; post 0.1 m wide along the path | The wall is found on every line; the post on one line or none, the same each time |
| SAR | Box in front of the near edge, whose shadow ends 1 m inside the area | The shadow's end is in the image |
| SAR | Bright strip on ground 20 m below the reference height, in front of the near edge, 30 degrees from the vertical, radar 3,000 m high | Appears inside if it is less than 35 m away |
| SAR | Margins: radar 3,000 m, near edge at 1,732 m, lowest ground 20 m below and highest top 30 m above the reference height | 63.2 m towards the radar |
| SAR | Margins on the curved Earth: radar 10,000 m, near edge at 100 km, top 100 m, no low ground | 1,086 m towards the radar, not 1,000 m |
| SAR | Rays at 100 km: a top of 100 m that is hit only by rays from the margin | It appears; more rays change no pixel |
| SAR | Very rough ground on which most neighbouring hits disagree | The waiting lists never hold more than 3.5 batches; the same image with another batch size |
| SAR | A sink that throws in each of its methods; cancellation before and after the first row; failure of the tracer before the first row | `AbortAsync` once if `BeginAsync` was called, otherwise no call; the first exception reaches the caller; `BeginAsync` never twice |
| SAR | Smooth surface turned by 90 and by 180 degrees from the mirror direction | No mirror echo |
| SAR | Radar 1,000 m high, roof 20 m high at 10 degrees from the vertical (995.74 m away) | No failure; the echo is left out |
| SAR | Slant range on ground with a step, and on a slope with three solutions | Ends every time; the solution with the smallest distance on the ground and its notice, or refused |
| SAR | Slant-range image over flat ground, speckle off | Same brightness as in ground range |
| SAR | Custom profile with a value above 1,000 | Refused when the imager is created |
| SAR | Hand-made contribution of weight 1/4 for a line 500 lines away, streamed | Arrives once; that line is not delivered before |
| SAR | `MaxRays` set below what the image needs | Stops with the finished share; after the first row the sink gets `AbortAsync` once and no `CompleteAsync`, before it no call |
| SAR | The same slope at 17 degrees, steeper than the beam (16.7 degrees) | All shadow |
| SAR | Slope facing the radar steeper than the beam's right angle | Top appears before the foot (layover) |
| SAR | Radar 100 m high, wall at 100 m | Double reflection at a slant range of 141.421 m at the foot, 141.640 m for a hit 10 m up; its energy counted once |
| SAR | Swath centre at 100 m on the ground, 40 m wide, radar 100 m high | Slant ranges of the edges 128.062 m and 156.205 m |
| SAR | Even ground, speckle off | The profile's value within 2 percent |
| SAR | Asymmetric scene, radar looking right and looking left | The image is turned, never mirrored |
| SAR | Slant range shorter than the height; near edge behind the point below the aircraft; area partly outside the region | Refused, naming the field |
| SAR | Aircraft flying straight at the area | Same pixels as from the side, plus the notice `sar.virtual-path` |
| SAR | Speckle on an even area, 1 and 4 looks | Spread of 1 and 0.5 times the mean; neighbours correlate as on page 55 |
| SAR | Point 100 km east of the radar, at 50 degrees north | Direction 90.00 degrees at the radar gives look direction 91.07 at the area; the centre lies abeam within one pixel |
| SAR | Neighbouring images, orientation and point requests | The table of tests in [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md) |
| SAR, moving | The six vehicles of the table in [57-sar-moving-vehicles.md](57-sar-moving-vehicles.md) | Displacement, range shift and smear as listed, within one pixel |
| SAR, moving | Standing vehicle, once as a target and once as a prop | The same pixels |
| SAR, moving | Vehicle behind the far edge, moving at 36 m/s | Its echo appears inside the image |
| SAR, moving | The same vehicle in an image that contains it and in one that shows only its echo | The same echo |
| SAR, moving | A wall, a waiting lorry and a moving lorry in front of a vehicle from outside | The first two hide it, the moving one does not |
| SAR, moving | 52 vehicles from outside; no data around one; no vehicles for the search area | The first 50 are drawn; the image without it; those inside the scene; each with a notice |
| SAR, moving | Random vehicles, aircraft at 20 to 100 m/s, exposures of 2 s and 32 s, also with the search area ending below the radar | Every one whose echo falls inside was in the search area |
| SAR, moving | Places, headings and speeds one by one, with the echo rule written out in the test | None with an echo in the image lies outside the search area, at both edges and along the path |
| SAR, moving | Vehicle outside the area whose echo falls inside, and the reverse | Echo without shadow; shadow without echo |
| SAR, moving | Lorry at 0.01 m/s and the same one parked, on the ground and in front of a wall | The same shadow, within one pixel at its edges |
| SAR, moving | Lorry 2 m in front of the image, and one 22 m in front | The first throws its shadow into the image, the second does not |
| SAR, moving | Two vehicles in front of the same spot | Hidden once |
| SAR, moving | Car 4.5 m long at 10 m/s along the path, 2 s | Shadow at the true place, ground about 23 percent darker |
| SAR and MTI | Same world, same moment, a vehicle from outside the scene of the image | SAR draws the vehicles that the target source gives to MTI: same identities and states. The plot alone tells where the image shows the echo (within 5 m) and the shadow (within 10 m, because it begins at the vehicle) |
| World | A waiting vehicle | One target with speed zero; no prop within its outline |
| Ray tracer | Random scenes, search tree against testing every triangle | The same hits |
| Ray tracer | Rays aimed at shared edges and corners | No ray passes through |
| Ray tracer | Contract of [50-sar-pipeline.md](50-sar-pipeline.md): miss, `AnyHit`, exclusive limits, both sides, short `hits` | As written there, for every tracer |
| Ray tracer | Many `TraceAsync` calls at once; disposal and cancellation while they run | Same hits as one after another; disposal waits; memory untouched once a cancelled call has completed |
| Ray tracer | A tracer made to fail while preparing, in the middle of a whole image, and after the first streamed row | Processor image identical to a direct one, with a notice, in the first two; `AbortAsync` in the third |
| Ray tracer | Height field against the same terrain as triangles | Equal distances within tolerance |
| Geodesy | Published reference points; there and back | Within 1 mm, or the precision the reference is printed with |
| Geodesy | Point 100 km north of 45 degrees north, height 0 | 785 m below the tangent plane, within 1 m. The value depends on place and direction: 783.9 m eastward on the equator |
| Elevation | Building placed on a surface model, also by changing the caller's list after `Scene.Create` | Refused; the scene does not change, nor do its outlines and its report |
| Elevation | Source without data only in the margin; only in the border for the resolution filter | Used, with the margin filled; the next source is tried |
| Elevation | Data version changes between resolving and rendering | `DataUnavailableException`, no other source. The terrain and the image each check it |
| Scene | Props with a seed, a credit and a notice | All three are in the image's `ProductInfo` |
| Elevation | Lake without a valid cell within 10 m of the shore; without any | Level from the wider search; no data, and the source does not cover the area |
| Elevation | Surface model with a tile fully built over | Wider tiles are used, or no data; a cell without an estimate never keeps the surface height |
| Elevation | Margin with missing land, loaded through two different areas | The same fill in both |
| Elevation | Synthetic lakeshore: no data on the lake, valid on land | The first source is used; the lake is flat at the shore's level |
| Elevation | Gap on land of 4 m; of 40 m | Filled; next source, or failure if the source is required |
| Elevation | Synthetic town: known ground plus boxes, given as a surface model | Estimated ground within a stated error; roofs not raised twice |
| Elevation | Two sources with different vertical datums | One of them serves the scene whole, and the product names its datum |
| Heights | Building with a tag, a level count, or neither | The right value and origin each time; a tag wins over a level count that gives another height |
| Heights | The worked examples of [35-height-and-terrain-rules.md](35-height-and-terrain-rules.md) | The listed heights and origins |
| Bridges | The three crossings of [35-height-and-terrain-rules.md](35-height-and-terrain-rules.md); a mapped height; a crossing at the end | The listed heights, marked as estimated; the mapped height, marked as tagged; a step, counted |
| Request inputs | No direction reference; no beam width; no sector angle | Refused each time, naming the field |
| Request inputs | Aircraft heading 90 degrees, centre direction 10 degrees | Azimuth 100 from the nose, 10 from true north |
| Request inputs | Centre 350 degrees, sector angle 40 degrees | From 330 to 10 degrees across north; not the same as a full circle |
| Request inputs | Each input for each product; sector across north | As the table in [20-shared-types.md](20-shared-types.md) says |
| PPI | Flat ground with one wall | Echo at the wall, nothing in the hidden stretch behind it |
| Weather | One uniform rain cell | Echo only inside; values from 0 to 1023 |
| Weather | Clear sky; block beyond the region | Value 0 and valid; `OutsideCoverage` |
| Spokes | Sector angle 40 degrees, beam width 3 degrees | 14 spokes, 3 degrees wide, 2.86 degrees apart |
| MTI | All three target types in one sector | A request returns its own type only |
| MTI | Target moving across the line of sight | No plot, but a simulation track |
| MTI | Target behind a hill | Neither plot nor track |
| MTI | The same target approaching and receding at 5 m/s; radar standing and flying, ground mode, detection probability 1 | Plots in all cases |
| MTI | Vehicles on mapped roads; no map | The product carries the OSM credit; an empty list with `roads.unavailable` |
| Regions | Radius 10 km, aircraft 5 km high, target 9.9 km away on the ground (11.1 km slant) | Seen |
| Spokes | Elevation centre 0 and opening 180; centre 45 and opening 100 | Accepted; refused |
| Spokes | Blocks half and mostly outside the region | Valid; `OutsideCoverage` |
| PPI | Even ground, walked with 2 and with 16 steps per cell | The same within 0.25 dB |
| JSON | Target number and seed above 2^53 | Written as text, which every reader keeps; read back unchanged |
| JSON | `SarInputs` with a polygon, written and read; a quadrangle that crosses itself | Unchanged; refused |
| Scene | Hand-built scene whose frame is not the requested one | The terrain names the scene's frame; `RenderAsync` refuses the scene |
| Random numbers | The three [published vectors](https://github.com/DEShawResearch/random123/blob/main/tests/kat_vectors) for Philox 4x32-10 | Exact match |

## Repeatability and concurrency

- The same request with 1, 2 and all cores, and for images with other block sizes: identical bits. MTI calculates on one thread; there the order of the targets does not matter.
- A hundred mixed requests, one after another, shuffled, and all at once: identical results.
- Two aircraft with overlapping regions: the same targets, identities and positions in the overlap.
- Adding, moving and removing a second aircraft: the first one's results stay the same.
- A target's position over a long period, sampled finely: no jump larger than its speed allows. Separately, 1 ms before and after each period border, asked in both orders and each with an empty cache: the same point within 1 mm. The test network contains one-way streets, a dead end and a part that cannot be reached.
- Every trip ends before its period does. A period of 60 s for ground targets is refused.
- For air targets heading and speed are continuous as well, and the turn rate stays within its limit.
- One of two waiting requests is cancelled: the other still gets its data.
- Cancelling an image at random moments: no work goes on after the call has ended, and its memory is released.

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

Measured with BenchmarkDotNet on a named machine, never as a pass or fail in the shared CI, whose machines vary. This also holds for the time until cancelled work stops (target: 250 ms). Recorded per slice: tree building time, rays per second by scene, seconds per image, peak memory, and time for an MTI scan with a cold and a warm cache.

The ray tracer's speed was measured in slice S2 and is in [50-sar-pipeline.md](50-sar-pipeline.md). The size limits and the measurements behind them are in [70-backend-use.md](70-backend-use.md).

## Graphics card

Decided on 2026-12-28 for slices C1 and C2. What is tested is on [page 50](50-sar-pipeline.md#the-graphics-card-version).

| Where | What | Slice |
| --- | --- | --- |
| CI, Linux, software device | The contract tests, the same class as for the processor version, and a small image against the processor's | C1 |
| CI, Windows and Linux, no device | The constructor does not throw, preparing fails at once with the reason; a software device alone is refused | C1 |
| CI, Windows and Linux, simulated card | Failure at every single step of starting, sending, building and tracing: everything taken so far is released once, in the right order. Calls from many threads, disposal while they run, cancelling at each point where something waits | C1 |
| CI, Windows and Linux, simulated card | Disposing the tracer, both ways: waits for scenes in use, ends within the time limit when the card does not answer, twice at the same time. The service container with the lines of [page 70](70-backend-use.md), disposed synchronously and asynchronously | C1 |
| CI, Windows and Linux, simulated card | The three failure tests: while preparing, in the middle of a whole image, after the first streamed row. Also: no answer; fall back switched off; new attempts after a lost card: none after two reported losses in a row, again after a finished image, several images on one lost device count once, none after the second time without an answer, also with finished images between | C2 |
| CI, Windows and Linux, simulated card | A driver that does not come back, at every single call from the start to the release, memory included: no image waits longer than the limit, the hang is named, the memory still counts, nobody else touches the card. Cancelling during each call for an image | C2 |
| CI, Windows and Linux, simulated driver | An answer that is missing as a whole, by half, in one hit or in one group; an old answer in memory used before; rays that did not arrive. None reaches the caller, the card gets no more work and nothing of it is released. For three of them also a whole image, which must equal the processor's in every bit. An address that does not fit | C2 |
| CI, Windows and Linux, simulated card, Release build | Rays that are not valid, one kind after the other, in the last place of a batch: refused, the card gets nothing and does not count as failed | C2 |
| CI, Windows and Linux, simulated card, Release build | One ray made invalid on its way to the card, in the middle of an image: the processor makes the image, the notice names the reason, and the same card makes the next image | C2 |
| CI, Windows and Linux, simulated card | A system that starts threads late or refuses them: the card is not given up and nothing is counted against it; cancelling ends the wait, and the work never begins; other images go on; each piece of work is done, cancelled or refused exactly once; no threads are left after many cards | C2 |
| CI, Windows and Linux, simulated card | The account: many images at the same moment, order of arrival, cancelling while waiting, waiting too long, another program taking memory meanwhile, too large even alone, everything given back after a failure | C2 |
| PC with a card, by hand, before every release | Contract tests; the images against the tolerance of M7; times | C1, C2 |
| PC with a card, by hand, once for C2 | The long run, the comparison for the other kinds of image and the final times, see below | C2 |

**The software device** is Mesa's lavapipe:

- It has offered ray queries [since Mesa 24.1](https://docs.mesa3d.org/relnotes/24.1.0.html). Tried on 2026-12-28 on GitHub's machines: the hits agree with the processor's and the device was never lost, although another project [lost it](https://github.com/codepawl/cook/issues/37) there. Figures and versions are on [page 67](../67-radar-products-software-card.md).
- **Pinned:** Ubuntu 24.04 and Mesa 25.2.8 with the packages from Ubuntu's [archive of a fixed day](https://snapshot.ubuntu.com/), 2026-12-20. If the archive cannot be reached, the job fails and says that this is the reason.
- **The compiled shader is checked in the same job,** because the pinned packages include the compiler. If the shader's source was changed without compiling it again, the job fails and prints the right file.
- **Vulkan's rule checker** (the validation layer) runs with all tests once more. The job fails if it reports anything, and also if it was not loaded. One part is off: the comparison of memory accesses between two submissions. The pinned version (1.3.275) reports false hazards there when several threads hand work over ([known fault](https://github.com/KhronosGroup/Vulkan-ValidationLayers/issues/7250), corrected in March 2024). Missing barriers within a submission are still found. The tests with the simulated driver check that nothing is used again before its fence was raised, and that a batch waits for its tree.
- **That part was tried once with a newer checker,** on 2026-12-28 on GitHub's machines, with the comparison between submissions on. The same 92 tests ran six times on each; all passed. This fits the known fault, and nothing points to our code:

  | | Checker 1.3.275, Mesa 25.2.8 (Ubuntu 24.04) | Checker 1.4.341, Mesa 26.2.4 (Ubuntu 26.04) |
  | --- | --- | --- |
  | Runs with a report | 5 of 6, only hazards between submissions | **0 of 6** |
  | Deliberate fault: not waiting for the fence | found | found |
  | Deliberate fault: no barrier between shader and copy | found | found |
  | The same missing barrier, comparison between submissions off | found | found |

  The newer checker compares what shaders read and write between submissions only on request (`syncval_shader_accesses_heuristic`); it was switched on here.
- **The tests fail, not skip, if the device is missing.** The job sets a variable that says a device must be there.
- The library refuses software devices. An internal switch, open to the tests only, allows them.
- It shows that the code follows the rules of Vulkan, not that the drivers of real cards work. Times on it mean nothing.

**Two parts are simulated:**

- **The card,** a second implementation of a small internal interface below the tracer: send a scene, trace, release; from C2 also read the free memory. The account, the turns, the waiting and the way back after a loss are above it, so they are tested without a card.
- **The driver** below the real implementation: Vulkan's functions, written for the tests. It finds no hits, but copies rays and answers as the commands say, and keeps account of what is created and released and of what each piece of work uses, and lets each call fail or hang in turn. Releasing something that running work uses is reported. Every buffer has an address of its own, and the driver reads the instance of the upper tree from the address that it is given, so an instance written to another place is reported too. So starting, sending, building and tracing are tested at every step without a card.

**Three places have no test of their own,** because neither simulation can reach them:

- **The check for a lost card after the hits were copied.** Nothing can be made to happen between the end of the wait and the copy. A loss that the wait itself reports is tested.
- **The place of a batch with an incomplete answer is not used again.** It is never given back. A test would not notice if it were: the card has been given up by then, so only a batch that begins in the same moment could take it.
- **An image cancelled in the same moment in which its wait for the old card ends.** It must not start a card. A cancellation during the wait is tested.

### Checks by hand for C2

All on a PC with a card, real data, speckle off where images are compared:

1. **Long run:** at least 300 images one after the other, then as many with four at once. Memory of the process and of the card at the start and at the end, read after everything is released: neither may grow with the number of images. Every image is compared with the first one of the same area.
2. **Comparison with the processor version for the kinds of image that the trial left out,** each inside the tolerance of M7:
   - turned image
   - slant range
   - several layers of rays
   - moving vehicles
   - two neighbouring images of a series, once both from the card and once one from each tracer
   - the edges of the five recognisable buildings, within one pixel
3. **Final times for M7,** as in the trial: from request to finished image, scene included, moving vehicles off, processor and card in turn. The load of the card and its greatest memory are recorded **throughout**. Before the start a short trial must show that the recording runs and gives values other than 0.

**Long run: passed (2026-12-28).** 1 x 1 km, 0.5 m pixels, RTX 3080, .NET 10, 19 threads, other programs running. All 600 images equal the first one of their area. Memory with no image in work:

| | Images | Process | Card, this process |
| --- | --- | --- | --- |
| One after the other | 0 | 955 MB | 146 MB |
| | 150 | 1,026 MB | 146 MB |
| | 300 | 1,031 MB | 146 MB |
| Four at once | 0 | 1,061 MB | 146 MB |
| | 300 | 1,052 MB | 146 MB |

- The card holds no scene at any of these readings. The 146 MB belong to the tracer, and to the driver for it; after it is disposed they are 0.
- The process grows during the first images and then stays level.

**One slow run, settled as likely the small cores (2026-12-28).** A run of the card tests on .NET 8 took 173 s instead of 11 to 27 s and had not ended some seconds after its summary; all tests had passed. Which cores it ran on was not recorded.

| Three runs each, beside the same load on the four small cores | Whole run | Closing after the summary |
| --- | --- | --- |
| Tests held on the same four cores | 54 to 84 s | 5 to 6 s |
| Tests free to use all cores | 5.5 to 6.3 s | 0.1 s at most |

- 25 further runs, 15 of them beside a long run, all stayed below 60 s.
- Since then the card tests run on all cores, with the time of each test recorded.

**Open: one failure of a test, seen once, cause unknown (2026-12-28).** `CardLossTests.Lost_cards_that_hang_when_they_are_closed_count_as_cards_that_do_not_answer` failed on the Windows build server after 16.3 s; the message was cut off. In 250 repeats there it did not fail that way again. It failed 14 times in another way, whose cause is known and removed: the wait for a thread counted as silence of the driver (see [page 50](50-sar-pipeline.md#a-card-that-fails)). Later repeats failed in about 2 of 100 runs because images came too late, but all of them ended. A cause that was found: each start of a new card held a thread of the pool. `PoolTests` checks that this stays removed. If the first failure comes back, the test prints which wait ran out and after how long, the state of each card, the driver call that hung and since when, the threads of the pool, and the tracer's reason.

**Explained: images that were late by themselves (2026-12-29).** `DriverHangTests.No_image_waits_longer_than_the_limit_wherever_the_driver_hangs` failed in about 1 of 100 repeats on the Windows build server, because an image ended only after 16 to 17 s. The test allows 15 s, and that stays.

- **Cause:** no single step. An image that has to start a new card passes about ten times from one thread to the next, and on the overloaded server each of these waits often took 1 to 4 s. In a trial that noted the time of every step, 552 of 31,108 images took more than 10 s. In the 128 slowest ones that were noted, the longest step typically took 22 % of the time. Every image ended.
- **Most of the crowd was the test's own:** it ran 32 cases at once, each with several threads. Now it runs 8. With `XRAYPRO_TEST_CROWD=1` it still runs 32, without the 15 s: every image must end by itself and as expected, and no card may be given up but the one that hangs. That way is for repeats, because the crowd has found real faults.
- **Not explained:** 127 of those 128 images ran on .NET 8.
- **Result:** with 8 at once, 212 of 212 repeats passed on the Windows build server. With the crowd of 32, 57 of 58 passed, and no image hung.

**Settled: a test held up its own signal in a crowd (2026-12-29).** The one failure in the crowd was `NewStartTests.End_of_the_tracer_does_not_wait_for_a_start_that_has_not_begun`: the new start had begun, although the test holds it. The test signalled on a thread of the pool and then blocked that thread for 30 s. .NET puts what follows the signal into the queue of that very thread, where others look only when the shared queue is empty. So the test heard of the hold only when it was over. This was reproduced by keeping the shared queue full. The library was not the cause. Now this test and two others signal through the shared queue. After that, 62 of 62 repeats with the crowd passed.

**Settled: an image could miss the end of a new card's start (2026-12-29).** Found by reading the code, never seen. Whoever waits now also looks for itself, see "A card that fails" in [50 SAR pipeline](50-sar-pipeline.md). `NewStartTests` leaves the message out on purpose, for a start that succeeds, one that fails, and the last call on the old card.

**Open: the card was really lost twice, and one image was wrong without any message (2026-12-28). In a trial on 2026-12-30 an answer was missing.** The cause is not known. Until it is, the graphics card is not released.

**First loss, 14:34:56, code `0bb1bf3`.** RTX 3080, driver 617.42, Windows 11, in a short trial of the timing program at 1 x 1 km with falling back switched off. The program ended with "The graphics card was lost.", as intended. The card worked again at once. The cause is not known.

- **What Windows noted:** error 153 of the driver at 14:34:56.655, which says only "Error occurred on GPUID: 100", and a report `LiveKernelEvent 141`: a part of the card did not answer in time.
- **Where it happened:** in the first image on the card in that process, while its first batches were on the way. The driver had reported the search tree and one batch as finished. For the batch that proves little: Vulkan may report this for a lost card too.
- **No piece of work of ours is long.** A scene travels in pieces of 16 MB, a batch has at most 32,768 rays. Measured earlier at 1 x 1 km: 8 ms for the trees, 15 ms on the card for all batches of an image together. Even eight times slower, as at the lowest clock, that is far below the 2 s after which Windows resets a card. This PC has no other value set.
- **Nothing waits for something late.** A batch waits on the card for the tree, but is handed over only after the processor has seen the tree finished.
- **The time was short as well.** By the recording, which reads twice a second, the scene reached the card at most about 0.7 s before the error. Before that the process had handed the card no work. So a time limit of 2 s must have begun before this work. This does not exclude a fault in our work that the driver notices at once.
- **Not different from two trials that passed** 33 and 38 minutes earlier: the card had rested for some seconds at 210 MHz, and the work began at that clock. Different was a browser without a window that another program ran. It is an unlikely cause: it ended about 8 s before the loss and draws in software.
- **The PC has had such errors before this project used the card:** error 153 with the same text on 2026-12-09 and 2026-12-10, two reports 141 on 2026-12-26. One of the two probably came from a graphics test of another program that was cut off; the rest is unexplained. That does not clear the library.
- **Not known:** what else used the card at that moment. The load by program was not recorded.

**Wrong image and second loss, 21:11.** The same code, PC and driver, 1 x 1 km, falling back switched on, a rest before every image so that the card goes back to its idle clock, five images in each process:

| Time | What happened |
| --- | --- |
| 21:06 to 21:11 | 25 images by the card, all equal |
| 21:11:28 | The first image of the sixth process differs from them. No error, no message, usual time (2.3 s). Only its checksum was kept, so it is not known where and how much it differs |
| 21:11:37 | The next image begins and hangs. The card is idle, with 193 MiB more taken than at rest |
| 21:16:38 | After 301 s the driver reports the card as lost. The processor makes the image, with the notice |
| 21:16:40 | The image after that comes from the card again and equals the first 25 |

- **Not a lead: the address of the corners and indices.** The library passes it on as the driver gives it, and Vulkan wants a multiple of 4 (VUID 03711 and 03712 of `vkCmdBuildAccelerationStructuresKHR`). All places within the block are multiples of 4. Its start is a multiple of the alignment that the driver names for such a buffer, and that is the same for every image. With an alignment of 4 or more, every image is right. The value on this card was not recorded; the next trial program records it. Since 2026-12-31 the library checks it, and the processor makes the image if it does not fit.
- **Falling back worked:** the image names the processor and equals the processor's image in every bit, and exactly one new card was started.
- **The time limit of 10 s did not work.** It held only for the wait for an answer; which call hung is not known. Since then it holds for every call of the driver ([page 50](50-sar-pipeline.md#a-card-that-fails)).
- **Windows noted nothing** this time.
- **In common:** both losses came after a rest of the card. The 600 images of the long run, without rests, had no fault. That is a lead, not a proof.
- **Looked for and not found:** a fault in the order of work on the card, by three readers, one of them independent.

**Trial of 2026-12-30: a missing answer, caught.** The same PC and driver, a rest of 6 s before every image. Before each batch the program fills the memory for the answer with a known pattern, and the card adds a proof for every 64 rays. The first finding ends a part of the trial.

| Part | Result |
| --- | --- |
| With the library, `2639fae` on `probe/batch-marker` | **Fault in the first image, 03:07:26.** Batch 19 with 32,768 rays was reported as done, but all its hits and all 512 proofs were still the pattern. The 18 other finished batches were complete |
| Without the library, a small program with a search tree | 100 images, 126,300 batches, none wrong |
| Without the library, the same program, computing only | 100 images, 126,300 batches, none wrong |

- **No error:** neither the driver nor Windows reported anything, and the card was not lost. The marker stopped the card's work, and the processor made the right image.
- **The answer did not come a little later.** A second look 0.10 to 0.19 s after the first found the same. Nobody looked after that.
- **The copy at the end was missing too,** not only the shader's result. It would have overwritten the pattern in any case, unless the card's own buffer held the same pattern, which is very unlikely.
- **Ruled out for this batch:** a leftover of an earlier one, because its memory was used for the first time; and, by the code, a pattern written after the answer.
- **Not known:** whether the driver, the card or the library is the cause, and whether the card began the batch at all. The values of the fence and the semaphore and the order of submission were not recorded. Two readers found no mistake in the code. The clean parts do not convict the library, because the fault is rare: on 2026-12-28 the library made 600 images without one.
- **Waking up is not enough to cause it.** All 200 images of the small program began at the idle clock of 210 MHz.
- **A guess:** the wrong image of 2026-12-28 has the same cause. Without a marker, an old answer in the same memory would be taken for the new one.

**In common, seen on 2026-12-31:** all three first faults came in the first image of a process: the first loss, the wrong image and the missing answer. That is 3 of 10 starts with a rested card. The next trial therefore uses many short processes.

**The marker is in the library since 2026-12-31** ([page 50](50-sar-pipeline.md#a-card-that-fails)). It makes such a fault harmless for the image, but does not remove its cause. **It cannot see:**

- a wrong hit in a complete answer, for example from a wrong search tree
- a single ray left out within a group of 64, if an old hit lies in its place on the card
- a gap in the rays before their end
- a lost card. It neither prevents the loss nor notices it before the driver reports it.

**What the check of the rays costs,** measured on 2026-12-31 on the processor (Intel Core i7-12700K, .NET 10.0.11), beside another program that took about one core:

- 3.5 ns for each ray and thread, inside the real imager with 12 threads, 1 x 1 km at 0.5 m. The first image of a process needs 4.5 ns. With 19 threads it is 4.3 ns.
- For the fastest recorded images on the card with 12 threads that makes 0.4 % at 1 x 1 km (23.14 million rays, 1.581 s) and 0.6 % at 2 x 2 km (84.33 million rays, 4.227 s). These times are older and were taken without the other program, so the share is rather too high than too low.
- A first test with rays that no cache held gave 1.2 %. In an image each batch is checked right after it was written, so that case does not occur there.
- Rejected: a cheaper test first, and the exact one only for doubtful rays. It saved less than a fifth of the time.

**Cannot be tested here:** cards by AMD and Intel, and Linux with a real card. The guide names what was tested.

## Real data

Run locally, because no extracts are committed:

- The test block (the lakefront around the town hall and the K42 media centre) uses the 1 m ground model, and the lake is complete.
- Five recognisable buildings lie where the map has them, within two pixels after allowing for layover.
- Shares of tagged, level-based and otherwise estimated heights, reported with the image.
- The look of the image is judged by the approver.

Three tests need the raw files and are skipped without `XRAYPRO_DATA`. Run on Windows on 2026-12-23 with the library code of `c2047c4`, all three passed:

- `ReadsOptionalCopernicusTile` and `RealTileTests`: the real terrain tiles are read and give a grid.
- `MeasureBuildingParts`: 2,851 buildings of the extract have parts. In 734 of them the parts cover less than 90 % of the outline; in the test place 11 of 13.

**Between Windows and Linux** results can differ slightly. No test of the repository compares the two systems; each runs the same tests. This is the same rule as in [40-simulation.md](40-simulation.md).

The workflow `Real data`, started by hand, measures the difference. Both systems load the same map extract and terrain files from their publishers, one system after the other, and check them. The demo then answers for the test place. It reports differences and does not fail because of them. Three runs on GitHub's machines (x64): on 2026-12-23 at `50e8be3`, on 2026-12-26 at `7908e1f`, the commit with the tag `v0.1.0`, and on 2026-12-27 at `36b6fc3`, the commit with the tag `v0.2.0`:

| Answer | Difference between the systems, 2026-12-23 | 2026-12-26, version `0.1.0` | 2026-12-27, version `0.2.0` |
| --- | --- | --- | --- |
| Air, ground, ships | The same 16, 87 and 5 tracks and 13, 23 and 2 plots; positions less than 0.00001 mm apart | The same 16, 85 and 5 tracks and 13, 20 and 2 plots; positions at most 0.000002 mm apart | The same 16, 84 and 5 tracks and 13, 20 and 2 plots; positions at most 0.000002 mm apart |
| Weather, PPI | None in 24,000 and 153,720 blocks | None | None |
| SAR image of the demo, 1000 x 1000, 256 grey values | None | None | None |
| SAR image of the sample, 2000 x 2000, 65,536 grey values from -30 to 0 dB | 138 of 4,000,000 pixels, each by one step (0.0005 dB) | 138 of 4,000,000 pixels, each by less than 0.0005 dB | 138 of 4,000,000 pixels, each by less than 0.0005 dB |

Values below -30 dB and above 0 dB are cut off in these images, so a difference there would not be seen.

## Open points

- **What holds memory after earlier tests is not known.** The memory test therefore measures in a process of its own. In 32 of 60 measurements on Windows the process of the tests still held more than 8 MB before the image, and in none of 60 on Linux.
