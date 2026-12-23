# Graphics card for SAR images: is it worth it?

classification: [ATTN-PUBLIC]

- **Scope:** How much faster can a graphics card make a SAR image, what does the traffic to the card cost, which technology fits, and which small trial decides before `Sar.Gpu` is built?
- **Keywords:** graphics card, GPU, ray tracing, Vulkan, Silk.NET, batches, transfer, LineTracer, M7, P-41, trial
- **Status:** forge: proposal, not decided. No code written, no package installed
- **Updated:** 2026-12-23
- **Sources:** own measurements of 2026-12-23 on the code of `8a253a5`, described below; [note 44](44-radar-products-graphics-card.md); [page 50](50-radar-products-design/50-sar-pipeline.md); published measurements linked in the text, read 2026-12-23

## Answer in short

- **The gain has a low ceiling.** If every ray cost nothing, the test block (1 x 1 km, real data) would be **1.5 times** as fast, a 2 x 2 km image of the same place 1.8 times.
- **Expected with a real card:** about **1.1 to 1.3 times** for the test block and 1.3 to 1.6 times for 2 x 2 km. This is a calculation, not a measurement.
- **M7 can probably be met as it is worded** ("measurably faster"), but on the test block only just.
- **Small batches must stay on the processor.** They are 86 % of the calls and 6 % of the rays. If all go to the card, the image can become slower than today.
- **Proposal:** do not build `Sar.Gpu` yet. After `0.1.0`, make a trial in two stages, with the limits below at which it stops.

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

**What a card would also give:** a free processor. Without rays the test block needs 11 s of processor time instead of 21 s, the town 8 s instead of 23 s. That matters to a server that makes several images at once.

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

Outside the repository, thrown away afterwards. It uses the unchanged library through `IRayTracer`, in the current process, with batches up to 1,024 rays answered by `ProcessorRayTracer`. It needs leave to load the two packages and a shader compiler.

| Stage | Contents | Stop if |
| --- | --- | --- |
| A Traffic | Real batches go to the card and back through an almost empty compute step. Hits come from the kept ones, as in section 1 | The test block is less than **1.25 times** or 2 x 2 km real data less than **1.5 times** as fast as today |
| B Rays | Triangles and terrain in the card's search tree, ray queries, real hits | The test block is less than **1.15 times** or 2 x 2 km less than **1.3 times** as fast, scene upload included; or the image misses the tolerance of M7 (0.13 dB, 0.001 % of the shadow mask) |

- Both measured from request to last row, median of five repeated images, throttling off for both versions, on this PC.
- Stage A is much smaller than B and answers the question that is most open: what a call costs here.
- The limits are my proposal. Below them the gain does not justify a second tracer, a native dependency and tests on several makers' cards.
- **My working time:** about half an hour for A and about an hour for B, builds and short runs included, waiting for the machine not. A rough estimate; finding faults in B is the uncertain part.

## To decide

1. Is a gain of about 1.1 to 1.3 times on the test block, and 1.3 to 1.6 times on larger real images, worth a graphics-card version? If not, step 6 and M7 are dropped or postponed, which changes the approved plan.
2. If it may be worth it: stage A after `0.1.0`, with the limits above and leave to load the packages. **This is what I recommend.**
3. Should M7 name a number instead of "measurably faster"? I suggest the limits of stage B.
