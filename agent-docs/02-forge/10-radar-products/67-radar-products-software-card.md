# Ray queries on a card emulated in software

classification: [ATTN-PUBLIC]

- **Scope:** Do ray queries work on the software device of GitHub's machines, which versions were tried, and how do holes in the terrain behave there?
- **Keywords:** lavapipe, llvmpipe, Mesa, ray query, software device, holes, not a number, collapsed triangles, CI, versions
- **Status:** forge: done on 2026-12-28
- **Updated:** 2026-12-28
- **Sources:** four trial runs in the CI on 2026-12-28. The trial program is not part of the library

## Result

- **Ray queries work there.** All hits agree with the processor's, and the device was never lost. So the CI job of slice C1 uses this device.
- **Holes in the terrain must not be sent as "not a number".** Collapsed triangles work.

## What was compared

32,768 rays, nearest hit and any hit, against `processor/1`. The scene: 600 free triangles above terrain of 100 x 100 m, in which every 97th corner has no data. Each case ran with one and with four threads, with the search tree given to the shader in both ways that Vulkan offers, and with Vulkan's rule checker, which was loaded and reported nothing.

| Holes in the terrain | Triangles | Hits, processor | One hits, the other misses | More than 1 mm apart | Greatest difference |
| --- | --- | --- | --- | --- | --- |
| Whole cells collapsed to one corner | 3,800 | 31,336 | 0 | 0 | 0.31 mm |
| Whole cells collapsed to one corner | 2,000,600 | 31,332 | 0 | 0 | 0.13 mm |
| First coordinate "not a number" | 3,800 | 31,336 | **586** | not evaluated | not evaluated |

- **"Not a number":** Vulkan [allows it](https://docs.vulkan.org/spec/latest/chapters/accelstructures.html#acceleration-structure-degenerate-prims) for triangles that shall never be hit. On this device triangles beside the hole are lost too: in all 586 cases the device missed ground that is there. Both Mesa versions below do it. That it is a fault in Mesa is a conclusion from the rules, not confirmed by its makers.
- **Collapsing only the triangles that touch the hole** is not enough. The contract leaves out the whole cell, so the device then hit ground where the processor does not: about 190 rays.
- **Real cards were not part of this trial.**

## Versions

| | Ubuntu 24.04.5 | Ubuntu 26.04.1 |
| --- | --- | --- |
| Mesa (`mesa-vulkan-drivers`) | 25.2.8-0ubuntu0.24.04.5 | 26.2.4-1ubuntu1~26.04.1 |
| LLVM inside it | 20.1.2 | 22.1.2 |
| Vulkan version of the device | 1.4.318 | 1.4.354 |
| Loader (`libvulkan1`) | 1.3.275.0-1build1 | 1.4.341.0-1 |
| Rule checker (`vulkan-validationlayers`) | 1.3.275.0-1 | 1.4.341.0-1 |

Extensions of the device: `VK_KHR_ray_query` revision 1, `VK_KHR_acceleration_structure` 13, `VK_KHR_deferred_host_operations` 4, `VK_EXT_memory_budget` 1. The machine had 4 processor cores; the device offers one queue.

**The CI job uses Ubuntu 24.04** with the packages of 2026-12-20 from Ubuntu's archive of old packages.

**Times there mean nothing,** and they vary a lot: the tree of 3,800 triangles usually took 0.13 s, but 1.2 to 3.5 s in some first runs.
