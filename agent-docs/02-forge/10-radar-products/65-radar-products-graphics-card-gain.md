# Graphics card for SAR images: is it worth it?

classification: [ATTN-PUBLIC]

- **Scope:** How much faster can a graphics card make a SAR image, what does the traffic to the card cost, which technology fits, and which small trial decides before `Sar.Gpu` is built?
- **Keywords:** graphics card, GPU, ray tracing, Vulkan, Silk.NET, batches, transfer, LineTracer, M7, P-41, trial
- **Status:** forge: active. Stage A of the trial passed its limits on 2026-12-27. Stage B passed its limits on 2026-12-28, and its images are inside the tolerance. `Sar.Gpu` is being built; slice C1 gives the same images on the real card, see [section 8](#8-slice-c1-on-the-real-card)
- **Updated:** 2027-01-01
- **Sources:** own measurements of 2026-12-23 on the code of `8a253a5` and of 2026-12-27 on `v0.2.0`, described below; [note 44](44-radar-products-graphics-card.md); [page 50](50-radar-products-design/50-sar-pipeline.md); published measurements linked in the text, read 2026-12-23

## Answer in short

- **Do not use `Sar.Gpu` yet** (added on 2027-01-01). The figures on this page were measured before the faults were seen: in later tests the card was lost twice, and one image was wrong without any message. The cause is not known yet.
- **The gain has a low ceiling.** If every ray cost nothing, the test block (1 x 1 km, real data) would be **1.5 times** as fast, a 2 x 2 km image of the same place 1.8 times.
- **Expected with a real card:** about **1.1 to 1.3 times** for the test block and 1.3 to 1.6 times for 2 x 2 km. This is a calculation, not a measurement.
- **The goal of M7** is now 1.15 times for the test block and 1.3 times for 2 x 2 km with real data. The expected range starts at about these numbers, so meeting it is not certain.
- **Small batches must stay on the processor.** They are 86 % of the calls and 6 % of the rays. If all go to the card, the image can become slower than today.
- **Decided on 2026-12-23:** `Sar.Gpu` is not built yet. After `0.1.0` is tagged comes a trial in two stages, then a new decision.
- **Stage A, the traffic alone, passed its limits on 2026-12-27:** 1.36 times for the test block (limit 1.25) and 1.56 times for 2 x 2 km (limit 1.5). The hits came from memory and the search tree on the card was missing, so this is not the gain of a finished version. See [section 5](#5-results-of-stage-a).
- **Stage B, real hits from the card, passed its limits on 2026-12-28:** 1.41 times for the test block (limit 1.15) and 1.64 times for 2 x 2 km (limit 1.3), and 1.56 and 1.74 times as many images per minute. The images agree with the processor version far inside the tolerance of M7. Only the first image of a new process is slower, by about 0.5 s. See [section 6](#6-stage-b-real-hits-from-the-card).
- **Adding up on the card as well** would make single images another 1.2 to 1.5 times as fast by [an estimate](#7-adding-up-on-the-card-an-estimate), but needs most of the image rules a second time.
- **The figures in sections 1 and 2 are from before `0.1.0`** (`8a253a5`). Section 5 measures "today" again on `v0.2.0`, without moving vehicles, and compares the limits with that.

## 1. What can be gained at most

**How it was measured:** a tracer around `ProcessorRayTracer` kept all hits of one image and gave them back in the next ones, at the price of a copy. So the rays cost almost nothing and all else runs as usual. The images were equal in every pixel to the traced ones.

PC: i7-12700K, 19 threads, Windows power throttling switched off, below-normal priority, 0.5 m pixels, no moving vehicles, output to an empty sink. Times in seconds from request to last row, for repeated images of one process.

| Image | Today | Rays cost nothing | At most |
| --- | --- | --- | --- |
| Test block, 1 x 1 km, real data | 2.07 | 1.41 | **1.5 times** |
| Same place, 2 x 2 km | 6.1 | 3.4 | **1.8 times** |
| Artificial town, 1 x 1 km | 1.56 | 0.64 | 2.4 times |
| Artificial town, 2 x 2 km | 6.3 | 2.0 | 3.1 times |
| Artificial town, 5 x 5 km | 33.9 | about 12, calculated | about 2.9 times |

**Where the time goes:**

| Part | Test block | Real, 2 x 2 km | Town, 1 x 1 km | Town, 2 x 2 km |
| --- | --- | --- | --- | --- |
| Find the area, load the scene | 0.89 s (43 %) | 1.7 s (28 %) | 0.02 s (1 %) | 0.2 s (3 %) |
| Triangles and search tree | 0.14 s (7 %) | 0.45 s (7 %) | 0.12 s (8 %) | 0.6 s (9 %) |
| **Rays** | **0.63 s (31 %)** | **2.5 s (42 %)** | **0.94 s (60 %)** | **3.9 s (62 %)** |
| Making rays, coverage, sums, filter, speckle | 0.40 s (19 %) | 1.4 s (22 %) | 0.50 s (32 %) | 1.7 s (27 %) |

- The parts are measured separately, so they add up only roughly. The last row could not be split further from outside.
- **Few runs:** 5 repeated images for each "today" figure at 1 x 1 km, one at 2 x 2 and 5 x 5 km; 2 to 3 images without rays. The 2 x 2 km figures include keeping the hits, which made the 1 x 1 km town about 5 % slower, so their ceiling is slightly too high.
- **5 x 5 km without rays was not run:** its hits need about 10 GB. The figure takes the time besides the rays from 2 x 2 km and lets it grow with the number of rays. A 5 x 5 km image with real data was not measured.
- **The first image of a process** takes 5.6 to 6.2 s for the test block, only 2.0 s of it after the search tree is ready. A card helps less there.

**Two things help more, or as much, without a card:**

- **Power throttling.** Where Windows keeps the process on its slow cores, the test block takes 9.8 s instead of 2.1 s. Free rays would bring that to 4.0 to 4.5 s; switching the throttling off brings 2.1 s. [Page 70](50-radar-products-design/70-backend-use.md) tells applications about it.
- **Keeping the prepared scene** between two images of the same area would save up to 0.8 s of 2.07 s on the test block, 1.6 times as fast. It helps only repeated requests and costs memory. An idea, not examined.

**What a card would also give:** a free processor. Without rays the test block needs 11 s of processor time instead of 21 s, the town 8 s instead of 23 s. That matters to a server that makes several images at once; the trial measures it (section 4).

## 2. What the traffic costs

**Batches `LineTracer` really sends**, counted over whole images:

| Image | Calls | Rays | Calls with up to 1,024 rays | Their share of the rays |
| --- | --- | --- | --- | --- |
| Test block | 9,092 | 24.5 million | 86 % | 5.6 % |
| Real, 2 x 2 km | 29,123 | 88.8 million | 85 % | 5.0 % |
| Town, 1 x 1 km | 13,121 | 29.4 million | 87 % | 7.4 % |
| Town, 2 x 2 km | 46,806 | 104.6 million | 86 % | 7.4 % |
| Town, 5 x 5 km | 271,306 | 604.8 million | 87 % | 7.8 % |

- The small calls come from halving, from reflections of halved rays and from the way back. Many have fewer than 64 rays, which the processor answers in 15 to 40 microseconds.
- The large calls are mostly full batches of 32,768 first rays.

**Price of one call.** On the same card model as in this PC (RTX 3080, Windows), another project [measured about 80 microseconds](https://github.com/ooples/AiDotNet.Tensors/issues/1160) for one Vulkan call with waiting, however small the work, and 30 to 45 for calls sent together. **Not measured here.**

| Test block | All batches to the card | Only batches above 1,024 rays |
| --- | --- | --- |
| Payload, 48 bytes per ray, at 25 to 10 GB/s | 0.05 to 0.12 s | about the same |
| Waiting, 30 to 80 microseconds per call | **0.27 to 0.73 s** | 0.04 to 0.10 s |
| Small batches on the processor | - | 0.10 s |

**So the payload is no problem, the number of calls is.** Expected time of a whole image, assuming 300 million to 1 billion rays per second on the card and that nothing overlaps:

| Image | Today | All to the card | Only large batches |
| --- | --- | --- | --- |
| Test block | 2.07 s | 1.7 to 2.3 s | **1.6 to 1.8 s** |
| Real, 2 x 2 km | 6.1 s | 4.5 to 6.4 s | **3.9 to 4.6 s** |
| Town, 1 x 1 km | 1.56 s | 1.1 to 1.9 s | 0.8 to 1.1 s |
| Town, 2 x 2 km | 6.3 s | 3.7 to 6.6 s | 2.8 to 3.7 s |
| Town, 5 x 5 km | 33.9 s | 22 to 38 s | 17 to 21 s |

- The ray speed is assumed. For comparison, [a published test](https://tellusim.com/rt-perf/) gives this card about 0.9 billion rays per second in a compute step and 8 billion with its ray tracing hardware, on orderly rays. Ours are less orderly after a reflection.
- Not included: uploading the scene, building the tree on the card, copying through staging memory. Overlap of card and processor would make it faster.
- **Mixing both tracers in one image** needs a rule: near a tie or an edge they may answer differently. The tolerance of M7 covers this on paper; the trial checks it.
- **Rejected: larger batches.** The large calls wait only 0.04 to 0.10 s in total, so there is little to win, and memory grows with the batch size.
- **Kept in reserve: the whole pipeline on the card.** It would also remove the 19 to 32 % for sums, but doubles the physics in a second language.

## 3. Which technology

**Vulkan through Silk.NET, as in P-41.** It is the only one of the six candidates with Windows and Linux, all three makers and ray tracing hardware. Second choice stays ILGPU: kernels in C#, but no ray tracing hardware.

| | Needs on the machine |
| --- | --- |
| Windows | The driver of the card. It brings `vulkan-1.dll`; no SDK |
| Linux | The driver of the card, or `mesa-vulkan-drivers` for AMD and Intel, and the loader `libvulkan1`. In a container also access to the card |
| Our package | `Silk.NET.Vulkan` and `Silk.NET.Vulkan.Extensions.KHR` 2.23.0, both MIT; finished shaders as files in the package |
| Building it | A shader compiler, only for whoever changes a shader |

- **A card without ray queries** is treated as no card: the processor version runs. A second search tree in a compute step would double the work for older cards.
- **Terrain:** as triangles in the same search tree for the trial, because that is the least work. The design asks for a compute step; which is better is a result of the trial.

**Testing without a card in CI:** Mesa's software device lavapipe [offers ray queries](https://vulkan.org/user/pages/09.events/vulkanised-2025/T5-Lucas-Fryzek-Igalia.pdf) and runs on the Linux runners.

- It can run the contract tests of `IRayTracer` and a small image. It proves correctness, never speed.
- **Pin its version.** Another project [found a fault](https://github.com/meshy-dev/ThreeRT/pull/387) in Mesa 25.2.0 to 26.2.5 and 26.3.0 that loses parts of a scene with switched-off objects, and builds a fixed version in about 3 minutes, then takes it from the cache.
- The test must fail, not skip, when no device is found.
- On Windows, CI tests only the way back to the processor. Speed and real drivers need a PC with a card, by hand before each release. **AMD and Intel cards cannot be tested here:** this PC has an NVIDIA card.

## 4. The smallest trial

Outside the repository, thrown away afterwards. It uses the unchanged library through `IRayTracer`, in the same process, with batches up to 1,024 rays answered by `ProcessorRayTracer`.

**Allowed, for the trial only:** Silk.NET and a shader compiler, stored outside the repository and off the system drive, the NuGet package folder of the trial included. Nothing is installed system-wide, no driver is changed, and nothing goes into `main`.

| Stage | Contents | Stop if |
| --- | --- | --- |
| A Traffic | Real batches go to the card and back through an almost empty compute step. Hits come from the kept ones, as in section 1 | The test block is less than **1.25 times** or 2 x 2 km real data less than **1.5 times** as fast as today |
| B Rays | Triangles and terrain in the card's search tree, ray queries, real hits | The test block is less than **1.15 times** or 2 x 2 km less than **1.3 times** as fast, scene upload included; or the image misses the tolerance of M7 (0.13 dB, 0.001 % of the shadow mask) |

- Both measured from request to last row, median of five repeated images, throttling off for both versions, on this PC.
- Stage A is much smaller than B and answers the question that is most open: what a call costs here.
- **The limits hold for single images.** Below them the gain does not justify a second tracer, a native dependency and tests on several makers' cards.
- **Exception:** if a single image misses its limit but the images per minute are clearly better, the trial does not end there. Both numbers go to the approver's side, who decides.
- **My working time:** about an hour for each stage, builds and the runs for images per minute included, waiting for the machine not. A rough estimate; finding faults in B is the uncertain part.

### Images per minute, several at once

The first user asks for one image after another along a line. There the free processor may count for more than the time of one image. So both stages also measure how many images are finished per minute, with and without the card.

**What to expect at most,** calculated from the processor time in section 1, small batches on the processor, if only the processor limits: about 1.6 times as many images per minute for the test block and 2 times for 2 x 2 km. The card, the memory bus and loading can lower that.

**How stage A measures it fairly.** Its hits come from memory, so without care the card would look better than it is. Rules:

1. **Exactly one copy of the hits.** The card returns 16 bytes for every ray, as it would with real hits. The kept hits are then copied into the result in place of the returned ones, because a real version copies the same amount out of the staging memory. Looking up and copying took less than 0.1 s of processor time per test block, of about 11 s, so an error here is small.
2. **The card is kept busy for as long as tracing would take.** With an empty compute step, several images would never wait for each other on the card. So the step runs for a set time per ray, once for 1 billion and once for 300 million rays per second. The slower one counts; the empty step is given as the upper limit only.
3. **Waiting threads sleep** and do not ask the card in a loop. Otherwise the waiting would use up the processor time that is to be shown as free.
4. **Each image loads its own scene** and sends its triangles to the card, although the hits belong to the same few areas. Building the tree on the card is missing in stage A and comes with stage B.
5. **Each version runs at its best.** One, two and four images at once, with the 19 threads shared among them; the best result of the version without the card is compared with the best of the one with it.
6. **Same work, same conditions:** the same areas in the same order, side by side along a line, throttling off. Images are counted over a fixed time after a warm-up, and the two versions take turns.
7. **Memory sets the limit:** the kept hits take 0.4 GB per test block and 1.4 GB per 2 x 2 km area, and all runs together stay below 4 GB. So the line has few different areas, repeated. If four images of 2 x 2 km do not fit, both versions run with fewer.
   **Changed before the measurement:** 2 x 2 km uses a single area, because the kept hits of two went over the 4 GB. Each image still loads its own scene and sends it to the card.

Processor time per image is recorded next to the images per minute. Stage B repeats the measurement with real hits; only that number counts for the decision to build.

### Adding up on the card, estimate only

The trial also gives a rough estimate, without building it, of what adding up the image on the card would gain as well. Its ceiling is known: the last row of the table in section 1, 19 % of the time for the test block and 22 % for 2 x 2 km with real data. That row also holds making the rays, coverage, filter and speckle, so the estimate first has to split it.

## 5. Results of stage A

Measured on 2026-12-27 from 11:20 to 11:41 on `v0.2.0` (`36b6fc3`), alone on the machine, on the PC of section 1 with an RTX 3080, driver 617.42. .NET 10, 19 threads, throttling off, no moving vehicles. Rays travel through staging memory; the step at 300 million rays per second counts. All images were equal in every pixel, and no kept hit was missing.

### Single images

| Image | Today | With the card | Gain | Limit |
| --- | --- | --- | --- | --- |
| Test block, 1 x 1 km, 5 pairs | 1.844 s | 1.356 s | **1.36 times** | 1.25 |
| Real, 2 x 2 km, 10 pairs | 5.563 s | 3.573 s | **1.56 times** | 1.5 |

Medians. Both versions took turns, image by image, and each went first in turn. All values in seconds, in the order of the pairs:

| Image | Version | Values |
| --- | --- | --- |
| 1 x 1 km | Today | 1.844, 1.849, 1.864, 1.816, 1.829 |
| | Card | 1.414, 1.307, 1.356, 1.300, 1.363 |
| | Gain | 1.304, 1.415, 1.374, 1.396, 1.342 |
| 2 x 2 km, first five | Today | 5.563, 5.522, 5.562, 5.600, 5.554 |
| | Card | 3.608, 3.439, 3.599, 3.463, 3.626 |
| | Gain | 1.542, 1.606, 1.546, 1.617, 1.532 |
| 2 x 2 km, second five | Today | 5.639, 5.600, 5.629, 5.559, 5.558 |
| | Card | 3.547, 3.662, 3.662, 3.416, 3.537 |
| | Gain | 1.590, 1.529, 1.537, 1.627, 1.571 |

- **The second five** were measured by a rule fixed beforehand: five more pairs if the limit lies within the spread of the gains or within 0.05 of it. Both sets count together.
- **2 x 2 km passes narrowly.** The fastest image of today against the slowest with the card still gives 1.508 times; for 1 x 1 km the same comparison gives 1.284.

**Other variants**, medians of five images each:

| Variant | 1 x 1 km | 2 x 2 km |
| --- | --- | --- |
| 1 billion rays per second | 1.42 times | 1.59 times |
| Empty step | 1.42 times | 1.62 times |
| 300 million, rays written straight into the card's memory | 1.38 times | 1.52 times |

A faster step would add little, and writing straight into the card's memory brings no clear gain.

### Images per minute, 1 x 1 km

Three areas, two rounds of 25 s, mean of the rounds. In brackets the processor time per image.

| At once | Today | With the card |
| --- | --- | --- |
| 1 | 23.7 (25.1 s) | 30.5 (14.7 s) |
| 2 | 30.0 (23.7 s) | 41.9 (13.9 s) |
| 4 | **32.4** (25.8 s) | **48.6** (14.4 s) |

Best against best: **1.50 times**. The empty step gives 1.51 times, 1 billion rays per second 1.50 times. 2 x 2 km was measured in stage B only.

### Price of one call

Microseconds per call with waiting, empty step, staging memory:

| Rays | One thread | 19 threads at once |
| --- | --- | --- |
| 1,025 | 56 | 283 |
| 8,192 | 88 | 503 |
| 32,768 | 178 | 2,010 |

### What these figures do not show

- **No search tree on the card and no real hits.** Building the tree, tracing and the differences between both tracers come with stage B.
- **Room left for that,** calculated from the medians: about 0.25 s per image at 1 x 1 km and 0.7 s at 2 x 2 km, then stage B is at its limits of 1.15 and 1.3 times.
- **Images per minute rest on kept hits.** Only stage B's figure counts for the decision to build.
- **One PC, one card, one place.**
- **The card was slower than set, not faster.** One full batch alone reached 223 million rays per second instead of 300 million, because it does not fill the card. So the result is on the careful side.

## 6. Stage B: real hits from the card

Triangles and terrain lie in one search tree on the card, and ray queries in a compute step answer the batches above 1,024 rays. Smaller ones stay with `ProcessorRayTracer`. Same PC, card, place and version as in section 5.

### Final times

Measured on 2026-12-28 from 00:02 to 00:29, alone on the machine. The simpler search tree counts, as fixed beforehand. Sending the scene and building the tree are included.

| Single images, 10 pairs, medians | Today | With the card | Gain | Limit |
| --- | --- | --- | --- | --- |
| Test block, 1 x 1 km | 1.914 s | 1.356 s | **1.41 times** | 1.15 |
| Real, 2 x 2 km | 5.894 s | 3.593 s | **1.64 times** | 1.3 |

All values in seconds, in the order of the pairs:

| Image | Version | Values |
| --- | --- | --- |
| 1 x 1 km | Today | 1.923, 1.972, 1.910, 1.918, 1.935, 1.893, 1.964, 1.872, 1.843, 1.851 |
| | Card | 1.363, 1.360, 1.374, 1.352, 1.363, 1.361, 1.331, 1.342, 1.298, 1.338 |
| | Gain | 1.411, 1.450, 1.390, 1.419, 1.420, 1.391, 1.476, 1.395, 1.420, 1.384 |
| 2 x 2 km | Today | 5.814, 5.920, 5.752, 5.868, 6.010, 5.843, 5.832, 5.964, 5.976, 6.095 |
| | Card | 3.632, 3.568, 3.521, 3.670, 3.661, 3.578, 3.581, 3.605, 3.555, 3.686 |
| | Gain | 1.601, 1.659, 1.634, 1.599, 1.642, 1.633, 1.629, 1.654, 1.681, 1.654 |

- **Not a narrow result.** The fastest image of today against the slowest with the card still gives 1.34 and 1.56 times.
- **Processor time per image** falls from 21.2 to 11.7 s and from 78.8 to 39.8 s.
- The tree for fast tracing gives 1.42 and 1.64 times, so practically the same.

**Images per minute,** two rounds, mean of the rounds. In brackets the processor time per image:

| At once | 1 x 1 km, today | 1 x 1 km, card | 2 x 2 km, today | 2 x 2 km, card |
| --- | --- | --- | --- | --- |
| 1 | 23.2 (25.6 s) | 30.3 (14.9 s) | 10.4 (78.7 s) | 17.0 (41.0 s) |
| 2 | 29.2 (24.6 s) | 41.3 (14.1 s) | **11.6** (80.9 s) | **20.2** (40.6 s) |
| 4 | **30.8** (23.4 s) | **48.0** (14.6 s) | 8.7 (63.2 s) | 15.6 (34.9 s) |

- **Best against best: 1.56 and 1.74 times.**
- At 2 x 2 km, four at once make fewer images than two, with and without the card. The cause was not examined.

**First image of a new process,** 1 x 1 km, three times each, opening the map files not included:

| | Today | With the card |
| --- | --- | --- |
| First image | 5.269, 4.988, 5.129 s | 5.557, 5.643, 5.895 s |
| Second image | 2.710, 2.837, 2.853 s | 1.957, 1.813, 1.945 s |

- **With the card the first image is about 0.5 s slower,** of which 0.43 s is starting the card. After the second image the card is ahead in total.
- The shader was compiled beforehand, as in a finished package.

**Conditions of this measurement:**

- **Windows power throttling was off for both versions:** they ran in the same process, which switched it off at every program start. The priority was below normal for both, with 19 threads.
- **Busy cores on average,** processor time divided by the time of the image: 11.1 today and 8.6 with the card at 1 x 1 km, 13.4 and 11.1 at 2 x 2 km. So neither version was held on the four slow cores.
- **The limit for the card's memory was raised before the start,** from 2,000 to 2,600 MiB in use. The check at 00:00 found 2,344 MiB and stopped the run before any value was measured. The load was idle, at most 2 %, and about 7.9 GB were free. Open desktop programs used the memory, among them an image editor, a browser and a chat program; how much each took is not known. Nothing was closed. The run started at 00:01:49, and all other limits stayed.
- **Another program ran beside it:** a background download used 0.4 to 0.8 of a processor core from about 00:04 to 00:06, during most of the single images at 2 x 2 km and the start of the next step. The gains of the pairs before it are about the same. Today's version was 6 % slower than in stage A; against that faster value the gain would be 1.55 times.
- **Not recorded:** the greatest memory of the card in use, because its recording was not started, and the card's load during the steps. The load was only read when each step began.

What follows was compared on 2026-12-27 and does not depend on a quiet machine, except for the times of the scene.

### Scene and search tree

| | 1 x 1 km | 2 x 2 km |
| --- | --- | --- |
| Triangles | 3.73 million | 11.2 million |
| Sent | 69 MB | 207 MB |
| Ready after, tree for fast tracing | 33 to 52 ms | 100 to 110 ms |
| Ready after, simpler tree | 29 ms, once 56 | 87 to 90 ms |
| Room | 250 ms | 700 ms |

- Sending, allocating, building and waiting are included. Shared machine, repeated builds; the very first build of a process took 185 ms.
- **Memory of the card at 2 x 2 km:** 1.6 GB while building and 1.0 GB afterwards; with the simpler tree 1.3 and 0.8 GB.
- **The simpler tree counts** in the final measurement. This was fixed beforehand: it needs less memory, and the images are about as fast.

### Images compared

Speckle off, 0.5 m pixels, simpler tree, pixels above the noise floor:

| | 1 x 1 km | 2 x 2 km | Limit |
| --- | --- | --- | --- |
| Pixels of the shadow mask that differ | 0 of 4 million | 0 of 16 million | 0.001 % |
| 99th percentile of the difference | 0.0013 dB | 0.0012 dB | 0.13 dB |
| Pixels above 0.13 dB | 32 | 117 | - |
| Pixels above 1 dB | 0 | **15** | - |
| Greatest difference | 0.36 dB | **6.2 dB** | - |

- The tree for fast tracing gives nearly the same figures and stays inside the tolerance too.
- A repeated image on the card was the same in every bit.
- The edges of the five recognisable buildings were not measured separately.

### Where card and processor answer differently

23 and 84 million rays were answered by both:

| Rays | 1 x 1 km | 2 x 2 km |
| --- | --- | --- |
| Same triangle or both miss, or the same answer to "is anything hit?" | all others | all others |
| Another triangle, distance equal or within 1 cm | 3,657 | 10,682 |
| Another triangle, 1 to 10 cm apart | 0 | 1 |
| Another triangle, more than 10 cm apart | 16 | 64 |
| Only one of the two hits anything | 0 | 3 |

- **On the same triangle** the distance is nearly always within 1 mm. The greatest difference is 97 mm.
- **More than 10 cm apart, or only one hit:** always at the edge of a triangle. One ray just catches it, the other passes.

**The 15 pixels above 1 dB come from ties.** Where two triangles are practically equally far away, for example along a common edge, card and processor sometimes name different ones. `LineTracer` takes the slope and the kind of surface from the named triangle, so the brightness changes although the place is the same. This was checked by giving single rays the processor's answer and making the image again:

| 2 x 2 km, rays with the processor's answer | Pixels above 0.13 dB | Above 1 dB | Greatest difference |
| --- | --- | --- | --- |
| None | 117 | 15 | 6.2 dB |
| The 67 that are more than 10 cm apart or hit only once | 117 | 15 | 6.2 dB |
| All 10,750 that name another triangle or hit only once | 63 | **0** | **0.36 dB** |

- At 1 x 1 km the last row leaves 20 of 32 pixels above 0.13 dB and the same greatest difference.
- **The remaining 63 and 20 pixels come from distances that differ by at most 1 mm,** most likely from rounding, as slice C1 found, see [section 8](#cause-of-the-63-and-20-pixels).
- A tie has no right answer, so this is not a fault of the card. A fixed rule for ties would have to hold in both tracers and would change today's images; it is not proposed.

## 7. Adding up on the card, an estimate

**Question:** what would be gained if the card not only traced the rays but also made the image from them? Nothing of it was built. A copy of the library with clocks in it measured where the time goes with real hits from the card; medians of five images, shared machine, speckle on:

| With the card, in seconds | 1 x 1 km | 2 x 2 km |
| --- | --- | --- |
| Whole image | 1.76 | 3.84 |
| Before the first ray: scene, triangles, search trees | 1.11 | 2.06 |
| Lines, filter, speckle and delivery, overlapping | 0.65 | 1.78 |

The same work in seconds of all threads together:

| Part | 1 x 1 km | 2 x 2 km |
| --- | --- | --- |
| Making the rays | 1.4 | 4.3 |
| Tracing, waiting for the card included | 2.9 | 6.9 |
| Reading the hits, deciding on halving, adding | 5.2 | 16.5 |
| Reflections | 0.3 | 0.9 |

- **Ceiling:** if everything after the first ray cost nothing, an image would be another 1.6 times (1 x 1 km) and 1.9 times (2 x 2 km) as fast.
- **Expected: another 1.2 to 1.4 times and 1.3 to 1.5 times.** This leaves 0.1 and 0.3 to 0.4 s for the rays on the card and allows about as much again for fetching the image, filter and speckle. That allowance is assumed.
- **Images per minute:** the processor time per image could fall from 11.8 to about 5 s and from 40.6 to about 19 s. If only the processor limited, that would be about twice as many images; the card and loading will lower it.
- **Moving only the adding brings little.** With the adding switched off, the 2 x 2 km image was 8 % faster; at 1 x 1 km the difference was lost in the disturbances of the machine. The time lies in reading the hits and deciding.
- **So nearly all of `LineTracer` would have to move,** with halving, reflections, kinds of surface and brightness: about 1,000 lines a second time, in the language of the shader. The processor calculates much of it in double precision, which is slow on most cards; in single precision the images would have to be compared anew.

## 8. Slice C1 on the real card

Measured on 2026-12-28 with the library's own `Sar.Gpu` as of `048dc24`, not the trial's code. Same card, driver, place and settings of the image as in section 6.

- **All tests for a card pass** on .NET 8 and .NET 10: 92 each, one of them skipped because it is for software devices only. In the test scenes, with and without holes, card and processor agree on hit or miss for every ray, and the distances are at most 0.25 mm apart.
- **The images are those of the trial.** Every figure of the comparison is the same: 32 and 117 pixels above 0.13 dB, 0 and 15 above 1 dB, greatest difference 0.36 and 6.2 dB, no difference in the shadow mask. A repeated image at 1 x 1 km had the same brightness in every bit; its shadow mask was not compared.

### Terrain with holes

The scenes of the trial had no corner without data, so its images and times hold as they are. They say nothing about holes. For that, corners were taken out of the real terrain at 1 x 1 km. Batches up to 1,024 rays stay on the processor, as in normal use:

| Corners taken out | Rays where only one of the two hits | Line of the ray to the nearest edge of the triangle that was hit | Shadow mask differs | Pixels above 0.13 dB |
| --- | --- | --- | --- | --- |
| None | 0 | - | 0 of 4 million | 32 |
| Every 97th, 18,920 | 57 | at most 0.05 mm | 0 | 31 |
| Every 7th, 262,173 | 35,168 | at most 0.07 mm | 97 (0.0024 %) | 18 |

- **This fits rounding at the edges.** Wherever only one of the two hits, the line of the ray passes an edge of the triangle within 0.07 mm. More holes have more edges. No ray showed a hole that was closed or too large by more than that; only the rays of these images were compared.
- **With every batch on the card,** however small, 42, 2,649 and 35,277 rays hit only once, and the shadow mask differs in 33, 39 and 99 pixels. Normal use does not do this.
- With every seventh corner missing the shadow mask is above the tolerance of M7 (0.001 %). Such a terrain is a test, not a case from real data.

### Cause of the 63 and 20 pixels

**Shown:** the pixels come from distances to the same triangle that differ by at most 1 mm between card and processor. With the processor's answer for all other differing rays, 63 and 20 pixels remain; with its answer for every nearest hit, none.

**Most likely:** ordinary rounding, made larger by `LineTracer`. It makes yes-or-no decisions with the distances, for example whether two hits lie on one surface or another ray is sent between them. Close to such a limit a tiny difference changes the decision, and with it the brightness of a pixel. The single decisions were not recorded.

**A control without the card supports this:** the processor's image against a second one from the processor, whose distances were changed at random by at most about the given amount. It gives differences of the same kind and size, not the same pixels.

| Compared with the processor's image | Above 0.13 dB, 1 x 1 km | 2 x 2 km | Greatest difference |
| --- | --- | --- | --- |
| Card, ties with the processor's answer | 20 | 63 | 0.36 dB |
| Processor, changed by up to 0.1 mm | 8 | 27 | 0.27 dB |
| Processor, changed by up to 0.25 mm | 30 | 106 | 0.31 and 0.34 dB |
| Card, every nearest hit with the processor's answer | 0 | 0 | 0 |

- **Reflections are not needed for it.** With reflections off, 28 of the card's 32 pixels and 107 of 117 are still there. In the control, changing only the rays of at most 100 m, which are the mirrored ones, gives 1 pixel.
- **Larger differences on the same triangle are not needed either:** with the processor's answer for the rays more than 1 mm apart, the number of pixels and the greatest difference stay the same.

### Where the time goes

Real data, speckle on, 12 threads, moving vehicles off, median of the last three images with the card. **Other programs ran beside it, and the process had lower priority, so these are not the final times;** those are measured with C2.

| | 1 x 1 km | 2 x 2 km |
| --- | --- | --- |
| Whole image, card (processor) | 1.58 s (2.36 s) | 4.31 s (7.24 s) |
| Sending the scene | 20 ms | 60 ms |
| Building the trees | 8 ms | 24 ms |
| Copying rays and hits, all threads together | 117 ms | 424 ms |
| Waiting for the card, all threads together | 203 ms | 696 ms |
| Tracing on the card itself, all batches together | 15 ms | 54 ms |
| Batches | 1,263 | 4,470 |

- **The tracing itself is a small part.** Copying and waiting are about 0.03 s of the image for each thread at 1 x 1 km and 0.09 s at 2 x 2 km. Nearly all the rest is work of the processor.
- **A first run did not ask Windows for full speed** and took 10 to 41 s for each image at 1 x 1 km, with and without the card. Other programs also ran then, so the two effects are not separated. Windows slows down processes without a window, see [page 50](50-radar-products-design/50-sar-pipeline.md).

## Decided on 2026-12-23

1. The small trial after `0.1.0` is tagged, then a new decision on whether `Sar.Gpu` is built.
2. M7 gets numbers, see [page 85](50-radar-products-design/85-build-order.md#milestones): 1.15 times for 1 x 1 km and 1.3 times for 2 x 2 km with real data.
3. The trial also measures images per minute and estimates adding up on the card.

The proposal for that decision is on [page 66](66-radar-products-sar-gpu-proposal.md). The technology (P-41 on [page 90](50-radar-products-design/90-choices-and-risks.md)) stays open until the decision after the trial.
