# Radar products design: index

classification: [ATTN-PUBLIC]

- **Scope:** How is the library built, module by module, and which page answers which question?
- **Keywords:** design, index, modules, principles, decided choices, reading guide
- **Status:** forge: active
- **Updated:** 2026-12-28
- **Sources:** [requirements](../../../../docs/02-requirements.md); [plan, step 2](../20-radar-products-plan.md); the pages in this folder
- **Sign-off:** approved on 2026-12-22 by the owner's representative at commit `c6cd2fc`; conditions on [85-build-order.md](85-build-order.md)

## State

The design is complete. The independent review asked for changes, which are included; what changed where is in the [review page](../60-radar-products-design-review.md). The second check asked for ten more corrections, which are included too. It was **approved on 2026-12-22**. The choices are on [90-choices-and-risks.md](90-choices-and-risks.md); P-02 was changed on 2026-12-25, and P-41 to P-46, the graphics-card version, were decided on 2026-12-28. The conditions of the approval are on [85-build-order.md](85-build-order.md).

The C# in these pages sketches the shape of the API; names may still change. Performance figures are planning figures from arithmetic, not measurements, unless a source is named.

## The design in ten points

1. `Core` holds shared types and interfaces; every other module depends on `Core` and on nothing else in the library.
2. `Geo` supplies map, terrain and buildings, `World` supplies aircraft, targets and props, and `Weather`, `Mti`, `Ppi` and `Sar` make products.
3. Modules meet only through `Core` interfaces, so an application can replace any of them with its own.
4. Buildings may only be placed on a ground model; a surface model must first be converted, and the conversion is recorded. Heights with different vertical datums are never mixed silently.
5. Every building height and roof carries its origin, so an estimate can never pass for a tagged value.
6. The simulated world is a function of seed, place and time, with no ticking state. Overlapping regions therefore agree, and concurrent requests cannot disturb each other.
7. A SAR image is ray-traced line by line along the flight path, straight into the image, without raw radar data. Its geometry is meant to be right; its brightness is invented and not calibrated. Moving vehicles come after the first image, displaced and smeared as a real radar shows them.
8. The ray tracer sits behind an interface that takes batches of rays, which suits both a processor and a graphics card.
9. Every result carries the credits of the data it was made from, and the file writers write them into the file.
10. Large images are produced in blocks, with a cost estimate before the start, a size limit, progress and cancellation.

## Reading guide

- To judge the design: read [90-choices-and-risks.md](90-choices-and-risks.md) first, then the pages it points to.
- To use the library from an application: pages 20 and 70.
- To build a module: pages 10, 20, 80 and 85, then the module's own page.

## Map

| File | What question it answers |
| --- | --- |
| [10-modules-and-packages.md](10-modules-and-packages.md) | Which modules exist, what may each depend on, and how are they packaged? |
| [20-shared-types.md](20-shared-types.md) | Which types, frames, units and request conventions do all modules share? |
| [30-data-sources.md](30-data-sources.md) | How do map, elevation and building data enter, with their type, origin and licence? |
| [35-height-and-terrain-rules.md](35-height-and-terrain-rules.md) | By which fixed rules are missing heights, roofs, bridges, water levels and ground filled in? |
| [40-simulation.md](40-simulation.md) | How does the world run, repeatably, around several aircraft and for concurrent requests? |
| [50-sar-pipeline.md](50-sar-pipeline.md) | How does an area become a SAR image, and what does it cost? |
| [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md) | How is a SAR area placed and turned, and what makes neighbouring images match? |
| [55-sar-image-formation.md](55-sar-image-formation.md) | Where does a hit land in the image, how bright is it, and how do speckle and display work? |
| [57-sar-moving-vehicles.md](57-sar-moving-vehicles.md) | Where does a moving vehicle appear, and what must the first image prepare for it? |
| [58-climb-of-roads.md](58-climb-of-roads.md) | How does a vehicle on a sloping road get its climb rate, in SAR and MTI? Approved 2026-12-27 |
| [60-weather-mti-ppi.md](60-weather-mti-ppi.md) | How do the other three products sample a sector, and what do they return? |
| [70-backend-use.md](70-backend-use.md) | How does a C# backend register, limit, cancel and stream the library's work? |
| [80-testing.md](80-testing.md) | How is correctness shown, with which known answers? |
| [85-build-order.md](85-build-order.md) | In which slices is it built, how is each checked, and when are version `0.1.0` and the project finished? |
| [90-choices-and-risks.md](90-choices-and-risks.md) | Which choices are decided, what was rejected, what could go wrong, and what is still open? |
