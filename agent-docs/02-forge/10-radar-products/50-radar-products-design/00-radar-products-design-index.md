# Radar products design: index

classification: [ATTN-PUBLIC]

- **Scope:** How is the library built, module by module, and which page answers which question?
- **Keywords:** design, index, modules, principles, proposed choices, part A, part B, reading guide
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [requirements](../../../../docs/02-requirements.md); [plan, step 2](../20-radar-products-plan.md); the pages in this folder
- **Sign-off:** none yet; the design needs an independent review and approval before module code is written

## State

Everything in this folder is **proposed**. Part A covers what research does not decide. Part B follows when the research notes arrive; each page lists its part B gaps in its last section, and [90-choices-and-risks.md](90-choices-and-risks.md) collects them.

No code exists. The C# in these pages sketches the shape of the API; names may still change. Performance figures are planning figures from arithmetic, not measurements, unless a source is named.

## The design in ten points

1. `Core` holds shared types and interfaces; every other module depends on `Core` and on nothing else in the library.
2. `Geo` supplies map, terrain and buildings, `World` supplies aircraft, targets and props, and `Weather`, `Mti`, `Ppi` and `Sar` make products.
3. Modules meet only through `Core` interfaces, so an application can replace any of them with its own.
4. Buildings may only be placed on a ground model; a surface model must first be converted, and the conversion is recorded. Heights with different vertical datums are never mixed silently.
5. Every building height and roof carries its origin, so an estimate can never pass for a tagged value.
6. The simulated world is a function of seed, place and time, with no ticking state. Overlapping regions therefore agree, and concurrent requests cannot disturb each other.
7. A SAR image is ray-traced line by line along the flight path, straight into the image, without raw radar data.
8. The ray tracer sits behind an interface that takes batches of rays, which suits both a processor and a graphics card.
9. Every result carries the credits of the data it was made from, and the file writers write them into the file.
10. Large images are produced in blocks, with a cost estimate before the start, a size limit, progress and cancellation.

## Reading guide

- To judge the design: read [90-choices-and-risks.md](90-choices-and-risks.md) first, then the pages it points to.
- To use the library from an application: pages 20 and 70.
- To build a module: pages 10, 20 and 80, then the module's own page.

## Map

| File | What question it answers |
| --- | --- |
| [10-modules-and-packages.md](10-modules-and-packages.md) | Which modules exist, what may each depend on, and how are they packaged? |
| [20-shared-types.md](20-shared-types.md) | Which types, frames, units and request conventions do all modules share? |
| [30-data-sources.md](30-data-sources.md) | How do map, elevation and building data enter, with their type, origin and licence? |
| [40-simulation.md](40-simulation.md) | How does the world run, repeatably, around several aircraft and for concurrent requests? |
| [50-sar-pipeline.md](50-sar-pipeline.md) | How does an area become a SAR image, and what does it cost? |
| [60-weather-mti-ppi.md](60-weather-mti-ppi.md) | How do the other three products sample a sector, and what do they return? |
| [70-backend-use.md](70-backend-use.md) | How does a C# backend register, limit, cancel and stream the library's work? |
| [80-testing.md](80-testing.md) | How is correctness shown, with which known answers? |
| [90-choices-and-risks.md](90-choices-and-risks.md) | Which choices are proposed, what was rejected, what could go wrong, and what is still open? |
