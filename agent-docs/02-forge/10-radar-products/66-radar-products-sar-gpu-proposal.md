# Proposal: build `Sar.Gpu` or not?

classification: [ATTN-PUBLIC]

- **Scope:** What `Sar.Gpu` would contain in slices C1 and C2, what it costs, how it behaves without a suitable card or when the card fails, how it is tested, and what the trial leaves open.
- **Keywords:** graphics card, GPU, Sar.Gpu, C1, C2, M7, P-41, fall back, device lost, lavapipe, proposal
- **Status:** forge: proposed on 2026-12-27, not decided. The final timing of stage B is still missing
- **Updated:** 2026-12-27
- **Sources:** the trial on [page 65](65-radar-products-graphics-card-gain.md); [page 50](50-radar-products-design/50-sar-pipeline.md), failure and fall back; [page 85](50-radar-products-design/85-build-order.md), step 6; code of `v0.2.0`

## Recommendation

**Build C1 and C2 if the final timing confirms the limits of M7** (1.15 times for 1 x 1 km, 1.3 times for 2 x 2 km). Leave adding up on the card out.

- **For it:** the images already agree with the processor version far inside the tolerance, and the scene costs little on the card. For a server that makes several images at once, the free processor counts as well.
- **Against it:** a second tracer has to be maintained, with a native interface where faults end the process instead of throwing an exception. It can be tested on real hardware of one maker only.
- **If the timing misses a limit:** don't build it. The trial stays outside the repository, and its results stay on page 65.

Three things would differ from the design:

1. **Terrain as triangles in the card's search tree,** not as a compute step. The trial did it this way: one search tree, very little shader code, and an accuracy inside the tolerance. It costs memory on the card, see below.
2. **Scenes of moving vehicles stay on the processor.** Every time step has a small scene of its own, and preparing each on the card would probably cost more than it saves. Large batches of their rays against the static scene can still go to the card.
3. **The application chooses the card itself.** Without that choice nothing changes for anyone, and the package `Sar` gets no new dependency.

## What would be built

| Slice | Contents |
| --- | --- |
| C1 Tracer on the card | New package `Sar.Gpu` with an `IRayTracer`: choice of the card, memory, sending the scene, search tree, ray queries, batches up to 1,024 rays on the processor. The contract tests, and the CI job with a software device |
| C2 Whole images | In `Sar`: `SarOptions.FallBackToProcessor`, the notice `sar.tracer-fallback` and the restart on the processor, all designed on page 50 but not built yet. Moving vehicles, the three failure tests, limits for the card's memory, the comparison with the processor version, guide and example |

## What it costs

| | Estimate |
| --- | --- |
| Code | 1,000 to 1,400 lines of C# and one shader of about 40 lines. The trial has about 950 lines, its measuring code included and without fall back or limits |
| Tests | 500 to 800 lines. The 17 contract tests exist and only need a class for the new tracer |
| Dependencies | `Silk.NET.Vulkan` and `Silk.NET.Vulkan.Extensions.KHR`, both MIT. The finished shader is a file in the package, so users need no shader compiler |
| Working time | About 2 to 4 hours for both slices, builds and tests included, review and waiting for the machine not. A rough estimate; the CI job with the software device is the uncertain part |
| Maintenance | Updates of Silk.NET and of the pinned software device. A check by hand on a PC with a card before every release. Every change of the ray rules has to be made in two tracers |

## When the card is missing or fails

| Case | What happens |
| --- | --- |
| No Vulkan, no card, a card without ray queries, or only a software device | The processor makes the image, with the notice `sar.tracer-fallback` |
| Too little memory on the card | Checked before sending, against what the driver reports as free; then the processor. Without this check Windows can move the card's memory into main memory: no error, only slow images |
| Card lost while the image is made, before the first row is delivered | The whole image starts again on the processor, with the notice |
| Card lost during a streamed image, after the first row | The image ends with an exception, as decided on page 50, because two versions must not be mixed |
| Card does not answer | Waiting has a time limit and then counts as a lost card, so the application never hangs |
| Next image after a lost card | One new attempt with a new device. If that is lost too, this tracer stays on the processor until it is made anew |
| `FallBackToProcessor` switched off | An exception instead of the processor version |

Page 50 already decides the way back to the processor, before and during an image, and the switch. New and proposed here are the memory check, the time limit and the new attempt after a lost card.

**Memory on the card,** measured in the trial with the simpler search tree: 2 x 2 km needs 1.3 GB while the tree is built and 0.8 GB afterwards. 5 x 5 km was not tried. Calculated by area it would need about 8 GB while building, so on many cards it would run on the processor.

## Tests

| Where | What |
| --- | --- |
| CI, Linux | Contract tests and a small image on Mesa's software device lavapipe, which offers ray queries, with a pinned version. The tests must fail, not skip, if the device is missing. The library refuses software devices, so the tests need an internal switch |
| CI, Linux and Windows | The way back to the processor: no device, too little memory, lost device before and after the first row, no answer. These use simulated failures |
| PC with a card, by hand before each release | Contract tests, comparison of the images with the tolerance of M7, times |

**Cannot be tested here:** cards by AMD and Intel, and Linux with a real card. The software device shows that the code follows the rules of Vulkan, not that those drivers work. The guide would name what was tested: Windows with an NVIDIA RTX 3080.

## What the trial does not cover

- **Moving vehicles.** All images were made without them.
- **Turned pictures, slant range and several layers of rays.** They use the same tracer, but were neither compared nor timed with the card.
- **5 x 5 km,** and any other place than the one with real data.
- **Failures.** No card was lost and no memory ran out.
- **A card that is in use by others,** by a game or a second application for example.
- **Hours of running,** as in a backend: memory that is not released, or a driver update while it runs.
- **The edges of the five buildings,** one point of M7, were not measured separately. The shadow mask was the same in every pixel.

## Adding up on the card: not now

By the estimate on [page 65](65-radar-products-graphics-card-gain.md#7-adding-up-on-the-card-an-estimate) it would make single images another 1.2 to 1.5 times as fast. For that, about 1,000 lines of image rules would have to exist a second time, in another language, and every later change of the image would have to be made twice. It can be decided later without changing C1 or C2.
