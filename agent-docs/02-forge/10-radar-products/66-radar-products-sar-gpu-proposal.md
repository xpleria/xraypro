# Proposal: build `Sar.Gpu` or not?

classification: [ATTN-PUBLIC]

- **Scope:** What `Sar.Gpu` would contain in slices C1 and C2, what it costs, how it behaves without a suitable card or when the card fails, how it is tested, and what the trial leaves open.
- **Keywords:** graphics card, GPU, Sar.Gpu, C1, C2, M7, P-41, fall back, device lost, lavapipe, proposal
- **Status:** forge: decided on 2026-12-28, C1 and C2 are built. The design pages hold; this page keeps the reasons
- **Updated:** 2026-12-28
- **Sources:** the trial on [page 65](65-radar-products-graphics-card-gain.md); [page 50](50-radar-products-design/50-sar-pipeline.md), failure and fall back; [page 85](50-radar-products-design/85-build-order.md), step 6; code of `v0.2.0`

## Decision

**Decided on 2026-12-28, as recommended below:**

- C1 and C2 are built, in this order, each on a branch of its own.
- P-41: Vulkan through Silk.NET, in `Sar.Gpu` only.
- The three points that differ from the design, the account of the card's memory, and `Tracer` in image and header.
- A series is strictly equal for `processor/1`. With an image from the card the tolerance of M7 holds.
- Adding up on the card stays out.

**Where it is now:** how it works on [page 50](50-radar-products-design/50-sar-pipeline.md#the-graphics-card-version), series on [53](50-radar-products-design/53-sar-area-and-neighbours.md#series-and-graphics-card), vehicles on [57](50-radar-products-design/57-sar-moving-vehicles.md), tests on [80](50-radar-products-design/80-testing.md#graphics-card), slices on [85](50-radar-products-design/85-build-order.md#step-6-graphics-card-version), choices on [90](50-radar-products-design/90-choices-and-risks.md). Where they differ from this page, they hold.

**Made more exact there:**

- If preparing fails, the image goes on with the processor instead of starting again, because nothing was traced yet.
- An image waits for the card's memory only if images of the same tracer finishing would be enough. The limit is read again at every check.
- The sent triangles are released once the tree is built. The trial kept them, so the figures for memory below are on the high side.

## Recommendation

**Build C1 and C2.** The condition was that the final timing confirms the limits of M7, and [it does](65-radar-products-graphics-card-gain.md#final-times): 1.41 times for 1 x 1 km (limit 1.15) and 1.64 times for 2 x 2 km (limit 1.3). Leave adding up on the card out.

- **For it:** the images already agree with the processor version far inside the tolerance, and the scene costs little on the card. For a server that makes several images at once, the free processor counts as well.
- **Against it:** a second tracer has to be maintained, with a native interface where faults end the process instead of throwing an exception. It can be tested on real hardware of one maker only.
- **The first image after a start is slower with the card,** by about 0.5 s at 1 x 1 km. The tracer should therefore be made when the application starts, not with the first request; the guide would say so.

Three things would differ from the design. **Accepted on 2026-12-27, valid since the decision of 2026-12-28:**

1. **Terrain as triangles in the card's search tree,** not as a compute step. The trial did it this way: one search tree, very little shader code, and an accuracy inside the tolerance. It costs memory on the card, see below.
2. **Scenes of moving vehicles stay on the processor.** Every time step has a small scene of its own, and preparing each on the card would probably cost more than it saves. Large batches of their rays against the static scene can still go to the card.
3. **The application chooses the card itself.** Without that choice nothing changes for anyone, and the package `Sar` gets no new dependency.

## What would be built

| Slice | Contents |
| --- | --- |
| C1 Tracer on the card | New package `Sar.Gpu` with an `IRayTracer`: choice of the card, memory, sending the scene, search tree, ray queries, batches up to 1,024 rays on the processor. The contract tests, and the CI job with a software device |
| C2 Whole images | In `Sar`: `SarOptions.FallBackToProcessor`, the notice `sar.tracer-fallback` and the restart on the processor, all designed on page 50 but not built yet. Moving vehicles, the three failure tests, the account of the card's memory, the name of the tracer in image and header, the long run, the comparison with the processor version, guide and example |

## What it costs

| | Estimate |
| --- | --- |
| Code | 1,200 to 1,700 lines of C# and one shader of about 40 lines. The trial has about 950 lines, its measuring code included and without fall back or limits |
| Tests | 700 to 1,000 lines. The 17 contract tests exist and only need a class for the new tracer |
| Dependencies | `Silk.NET.Vulkan` and `Silk.NET.Vulkan.Extensions.KHR`, both MIT. The finished shader is a file in the package, so users need no shader compiler |
| Working time | About 3 to 5 hours for both slices, builds and tests included, review and waiting for the machine not. A rough estimate; the CI job with the software device is the uncertain part |
| Maintenance | Updates of Silk.NET and of the pinned software device. A check by hand on a PC with a card before every release. Every change of the ray rules has to be made in two tracers |

## When the card is missing or fails

| Case | What happens |
| --- | --- |
| No Vulkan, no card, a card without ray queries, or only a software device | The processor makes the image, with the notice `sar.tracer-fallback` |
| Too little memory on the card | Checked and reserved before sending, see [below](#several-images-at-once); then the processor. Without this check Windows can move the card's memory into main memory: no error, only slow images |
| Card lost while the image is made, before the first row is delivered | The whole image starts again on the processor, with the notice |
| Card lost during a streamed image, after the first row | The image ends with an exception, as decided on page 50, because two versions must not be mixed |
| Card does not answer | Waiting has a time limit and then counts as a lost card, so the application never hangs |
| Next image after a lost card | One new attempt with a new device. If that is lost too, this tracer stays on the processor until it is made anew |
| `FallBackToProcessor` switched off | An exception instead of the processor version |

Page 50 already decided the way back to the processor, before and during an image, and the switch. New here are the memory check, the time limit and the new attempt after a lost card.

**Memory on the card,** measured in the trial with the simpler search tree: 2 x 2 km needs 1.3 GB while the tree is built and 0.8 GB afterwards. 5 x 5 km was not tried. Calculated by area it would need about 8 GB while building, so on many cards it would run on the processor.

### Several images at once

A check of the free memory alone is not enough: four images that look at the same moment see the same free memory and together take too much. So the tracer keeps one account of the card's memory for all its images. Nothing of this is built or tried.

- **Reserve first, then send.** The driver names the size of a search tree before it is built, so the need is known. Checking and reserving are one step, under a lock. The memory is given back when the scene is released.
- **The account has a limit:** a share of what the driver reports as available to this process, 80 % as a start value, or less if the application sets a limit.
- **Only one search tree is built at a time.** Building needs more memory than keeping, 1.3 against 0.8 GB at 2 x 2 km, but takes only about 0.1 s. Four such images then need about 3.7 GB instead of 5.2 GB.

| Case | What happens |
| --- | --- |
| The image fits, but others hold the memory | It waits, in the order of arrival, and can be cancelled |
| It has waited too long, 10 s as a start value | The processor makes it, with the notice. Otherwise a slow receiver of a streamed image could hold up all others |
| It would not fit even alone | The processor makes it at once, with the notice |
| Another program has taken the rest | The reported memory is read again before each scene. If it is too little although the account has room, the processor makes the image at once, because nobody tells when the other program ends |
| Another program takes memory after the check | If the driver refuses, the processor makes the image. If it moves memory out of the card instead, the image is right but slow, and the tracer does not notice |

- **Why wait and not go to the processor at once?** Otherwise the load of the moment would often decide which tracer makes an image. Waiting keeps that rare.
- **Nobody waits for each other in a circle:** an image reserves once, before its first ray, and needs nothing more from the card's account until it is finished.
- **A second process** with the same library counts as another program. The accounts do not know each other.
- The [reported memory](https://docs.vulkan.org/refpages/latest/refpages/source/VK_EXT_memory_budget.html) is a guideline by its own description and needs a Vulkan extension. Without the extension the limit is half of the card's memory, a start value.

## Which tracer made an image?

**Today:** `ProductInfo.Profiles` holds the name of the tracer as its last entry, `processor/1`, beside the names of the brightness profile and of the scene's rules. So a returned image already says it, but nothing marks which entry is the tracer. `SarImageHeader`, which a streamed image gets, does not say it at all.

**New in the public interface:**

| Member | Contents |
| --- | --- |
| `SarImageHeader.Tracer` and `SarImage.Tracer` | Name of the tracer that made the image, always set, also without a fall back. Not a required member, so existing code that builds a header still compiles |
| `ProductInfo.Profiles` | Unchanged; the same name stays in it |
| The card's tracer | Named `vulkan/1`. Model and driver of the card are properties of the tracer, not of the image, so that a server does not tell them to its clients by accident |

- After a fall back the image names `processor/1`, and the notice gives the reason. Header and `ProductInfo` are built before the tracing today and would have to be built after the choice is final. The header is only handed over with the first row, so that is possible.
- An image from the card also has rays that the processor answered, the small batches. That is part of `vulkan/1`.

### Neighbouring images of a series

**The tolerance of M7 is met, the promise of a series is not.** [Page 53](50-radar-products-design/53-sar-area-and-neighbours.md) promises equal values where two images overlap, with a relative difference below 0.001, which is 0.004 dB. That is much stricter than the 0.13 dB of M7.

| Two images of a series | Where they meet |
| --- | --- |
| Both from the processor | Equal, as today. Tests check it |
| One from the card, one from the processor | Inside the tolerance of M7: the shadow mask was the same, and 99 % of the pixels differ by at most 0.0013 dB. About one pixel in a thousand differs by more than 0.004 dB, and single ones by up to 6.2 dB |
| Both from the card | **Not measured, probably not equal in every pixel.** The processor always gives a tie to the lower triangle number. The card has no such rule: in the trial its two kinds of search tree already named different triangles at some ties, and another image has another scene and so another tree |

- The figures come from whole images without speckle, not from edges. An edge is nothing special for the rays, so the same is expected there. A seam should not be visible, but single pixels can differ.
- **Decided:** the strict promise holds for `processor/1`. As soon as an image from the card takes part, the tolerance of M7 holds. Page 53 says so, the guide follows with C2, and C2 measures it.
- **Who needs equal pixels** chooses the processor for the whole series. A series is not tied to a tracer automatically, because the card can fail between two images.
- **Rejected: a rule for ties on the card.** The card would have to report every hit at nearly the same distance to the shader. That costs speed, and rounding would still make some ties come out differently.

## Tests

| Where | What |
| --- | --- |
| CI, Linux | Contract tests and a small image on Mesa's software device lavapipe, which offers ray queries, with a pinned version. The tests must fail, not skip, if the device is missing. The library refuses software devices, so the tests need an internal switch |
| CI, Linux and Windows | The way back to the processor: no device, too little memory, lost device before and after the first row, no answer. These use simulated failures |
| CI, Linux and Windows | The account of the card's memory, with a simulated card: many images at the same moment, waiting in order, cancelling while waiting, waiting too long, another program taking the rest |
| PC with a card, by hand before each release | Contract tests, comparison of the images with the tolerance of M7, times |

**C2 is done only when these two checks on a PC with a card have passed as well:**

1. **A long run.** Some hundred images one after the other, then as many with several at once. Memory of the process and of the card at the start and at the end, read after everything is released. Neither may grow with the number of images. The images are compared with the first one of the same area.
2. **The tolerance of M7 for the kinds of image the trial left out:** turned images, slant range, several layers of rays and moving vehicles. Also two neighbouring images of a series, once both from the card and once one from each tracer.

**Cannot be tested here:** cards by AMD and Intel, and Linux with a real card. The software device shows that the code follows the rules of Vulkan, not that those drivers work. The guide would name what was tested: Windows with an NVIDIA RTX 3080.

## What the trial does not cover

- **The greatest memory of the card with several images at once.** It was not recorded; the figures above for four images are calculated.
- **Moving vehicles.** All images were made without them.
- **Turned pictures, slant range and several layers of rays.** They use the same tracer, but were neither compared nor timed with the card.
- **5 x 5 km,** and any other place than the one with real data.
- **Failures.** No card was lost and no memory ran out.
- **A card that is in use by others,** by a game or a second application for example.
- **Hours of running,** as in a backend: memory that is not released, or a driver update while it runs.
- **The edges of the five buildings,** one point of M7, were not measured separately. The shadow mask was the same in every pixel.

## Open points

- **C1: 63 pixels at 2 x 2 km and 20 at 1 x 1 km differ by more than 0.13 dB and are not explained by ties,** see [page 65](65-radar-products-graphics-card-gain.md#where-card-and-processor-answer-differently). The greatest difference among them is 0.36 dB, and the images are inside the tolerance. **Answered on 2026-12-28:** they come from distances that differ by at most 1 mm, most likely from rounding, see [page 65](65-radar-products-graphics-card-gain.md#cause-of-the-63-and-20-pixels).
- **C2: do two images of a series from the card match where they meet?** See above.

## Adding up on the card: not now

By the estimate on [page 65](65-radar-products-graphics-card-gain.md#7-adding-up-on-the-card-an-estimate) it would make single images another 1.2 to 1.5 times as fast. For that, about 1,000 lines of image rules would have to exist a second time, in another language, and every later change of the image would have to be made twice. It can be decided later without changing C1 or C2.
