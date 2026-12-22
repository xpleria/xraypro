# Choices, risks and open points

classification: [ATTN-PUBLIC]

- **Scope:** Which choices does the design propose, what was rejected, what could go wrong, and what is still open?
- **Keywords:** proposed choices, rejected alternatives, risks, open questions, recommendations, part B
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** the other pages of this design

Nothing on this page is decided until the design is approved.

## Proposed choices

| No. | Choice | Main alternative rejected, and why | Page |
| --- | --- | --- | --- |
| P-01 | Every module depends on `Core` only | Products referencing `Geo` and `World` directly: simpler wiring, but no module could be used alone | [10](10-modules-and-packages.md) |
| P-02 | `net10.0` only | Also `netstandard2.0`: wider reach, but loses the vector types and doubles testing | [10](10-modules-and-packages.md) |
| P-03 | One class interprets the four request inputs | Each module reads them itself: a changed reading would touch four modules | [20](20-shared-types.md) |
| P-04 | Modules share scene features, not triangles | One shared triangle mesh: too fine for PPI at long range | [20](20-shared-types.md) |
| P-05 | Ground and surface models are different types; buildings need ground | A flag and a warning: easy to overlook, and the error is invisible in the picture | [30](30-data-sources.md) |
| P-06 | Each building attribute has its own origin and an ordered list of sources | One height field with an "estimated" flag: no room for a second source or for roofs | [30](30-data-sources.md) |
| P-07 | Credits are a required part of every result and every file | A global credits text: wrong as soon as two sources are mixed | [30](30-data-sources.md) |
| P-08 | The world is a function of seed, place and time | A stepped simulation: conflicts with repeatability, overlap and concurrency | [40](40-simulation.md) |
| P-09 | Bit-identical on one machine, within tolerance across systems | Bit-identical everywhere: needs own versions of the mathematical functions | [40](40-simulation.md) |
| P-10 | Ray tracing directly into the image, line by line | Raw signal simulation: far more cost than the required realism needs | [50](50-sar-pipeline.md) |
| P-11 | The ray-tracing interface takes batches of rays | "Render a block": faster on a card, but the physics exists twice | [50](50-sar-pipeline.md) |
| P-12 | Own ray tracer in C#, terrain as a height field | Embree: faster, but native and not C# | [50](50-sar-pipeline.md) |
| P-13 | Pixel sums in 64-bit integers | Floating-point sums: vary with the threads | [50](50-sar-pipeline.md) |
| P-14 | Weather and PPI share one spoke type and the range 0 to 1023 | Separate types: the same fields twice | [60](60-weather-mti-ppi.md) |
| P-15 | Tracks come through `ITrackSource` | Tracks built inside the scan: a tracker would need a rewrite | [60](60-weather-mti-ppi.md) |
| P-16 | No registration package and no background service | A hosting package: depends on every module | [70](70-backend-use.md) |
| P-17 | One terrain source per scene; different vertical datums are never combined without a conversion | Blending at the seam: hides a height step that is not real | [30](30-data-sources.md) |
| P-18 | Exported products contain no map identities or road geometry | Adding them for convenience: could turn a track export into a map database | [30](30-data-sources.md) |

## Questions for the approver

Each has a recommendation that the design already follows, so silence costs nothing. None blocks part B.

1. **Who flies the radar aircraft?** (a) The application supplies positions over time; (b) the library flies them on built-in patterns; (c) both. *Recommendation: c.* The interface is the same, and the demo program needs (b).
2. **How long is a SAR area along the flight path, when it is given by slant range and swath width?** The four inputs do not say. (a) As long as the swath is wide; (b) a required fifth input. *Recommendation: a, with an optional input to change it.*
3. **From where does the sector angle count?** (a) True north; (b) the aircraft's nose. *Recommendation: a by default, b selectable.* A backend that means (b) and does not say so would get a plausible but wrong sector.
4. **What if only a surface model exists?** (a) Estimate the ground, add buildings and mark the result; (b) refuse; (c) use the surface without separate buildings. *Recommendation: a, with b and c selectable.* With (b) there is no SAR image outside places with a ground model; with (c) there are no building shadows.
5. **Are moving vehicles missing from SAR images acceptable?** (a) Yes, parked cars only; (b) draw them as if standing still. *Recommendation: a.* In a real image a moving target is displaced or smeared, so (b) would look right and be wrong.
6. **Is "within tolerance" between Windows and Linux enough?** *Recommendation: yes.* Repeatability on one system is exact.

## Risks

| Risk | Effect | Answer |
| --- | --- | --- |
| The C# ray tracer is slower than assumed | Long waits, small limits | Measured in the first slice, before the rest is built. Then vector instructions and wider trees; the first hit by drawing triangles as a further option |
| Road routes for a large region are slow at first | A slow first ground scan | Measured in the first World slice; fallback in [40-simulation.md](40-simulation.md) |
| Ground estimated from a 30 m surface model is poor in towns | Buildings stand too high or too low, with wrong shadows | Marked in the result and tested on a synthetic town. The test place uses a true ground model |
| Almost all building heights are estimates | Shadows are correct for the assumed height, not for the real building | Marked with counts; room for a further source |
| Map outlines are broken or overlap (building and building part) | Holes, double walls | A tolerant triangulation; a building with parts is drawn from its parts; broken outlines are skipped and counted in a notice |
| A PPI or MTI region needs map data for thousands of square kilometres | Memory, loading time | Coarse detail on request, tiles, a size limit. How OSM data are obtained is still open |
| A licence duty that the design does not foresee | Changes to result types | Credits carry duties as data; sources are never merged in storage. Two questions are open: the class of exported tracks and raw spokes, and whether the published height rule meets ODbL section 4.6(b) for public images |
| `Core` grows into a store for everything | Modules become coupled again | Rule in [10-modules-and-packages.md](10-modules-and-packages.md), and a public API file under review |

## Experiments

None is needed before approval. The one open number, rays per second in C#, does not decide between designs: the requirement already fixes C#, and P-10 to P-13 hold at any speed. It sets limits and defaults, so it is the first thing step 3 measures.

## Still to come in part B

- Each page's section "Left for part B", from the research notes. Part A already takes in note 41 where it touches the types: elevation kind, vertical datum, credits and exported fields.
- The build order for steps 3 and 4 in slices, each with files, interfaces and a done-check.
- The milestone plan with a check per milestone, and the criteria for a finished first version: a tagged version on GitHub with the demo program and documentation.
- Remaining choices for the approver, with options and recommendations.
