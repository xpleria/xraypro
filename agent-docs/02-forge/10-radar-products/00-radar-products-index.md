# Forge topic index: radar products

classification: [ATTN-PUBLIC]

- **Scope:** What is this workstream's goal and scope, and which file answers which question?
- **Keywords:** radar products, SAR, MTI, weather, PPI, forge, index, goal, scope, reading guide, map
- **Status:** forge: active
- **Updated:** 2026-12-28
- **Sources:** the plan and progress files in this folder
- **Sign-off:** commenced by the owner on 2026-12-22; reference: owner decision of that date; design approved on 2026-12-22 by the owner's representative

## Goal

Build the library described in [the requirements](../../../docs/02-requirements.md), from research through an approved design to a first SAR image of a real city block and the other modules.

## Scope

In: the research, the design, the modules Core, Geo, World, Weather, Mti, Ppi and Sar, the demo program, moving vehicles in SAR images, and the graphics-card version of the ray tracer. Out: a tracker that derives tracks from plots; it comes later behind its interface.

## Status

Research is complete and the design is written and independently reviewed. It was approved on 2026-12-22, and building has started with slice S1. Full state: [30-radar-products-progress.md](30-radar-products-progress.md).

## Reading guide

- Read the progress file first for the current state.
- Read the plan for the steps, their acceptance checks and the shape of each deliverable.
- Read the design index for the structure, and its page on the build order for the slices and their checks.

## Map

| File | What question it answers |
| --- | --- |
| [20-radar-products-plan.md](20-radar-products-plan.md) | Which steps lead to the first modules, and when is each one done? |
| [30-radar-products-progress.md](30-radar-products-progress.md) | What is verified, what is broken, and what is next? |
| [41-radar-products-data-sources.md](41-radar-products-data-sources.md) | Which data can radar products use, and what notices and height estimates are needed? |
| [42-radar-products-sar-geometry.md](42-radar-products-sar-geometry.md) | Which SAR geometry, sampling and image effects should the simulation reproduce? |
| [43-radar-products-radar-formats.md](43-radar-products-radar-formats.md) | Which measurements, tracks, spokes and image formats should the library model or export? |
| [44-radar-products-graphics-card.md](44-radar-products-graphics-card.md) | Which graphics-card backends fit the SAR ray tracer, and what must its interface guarantee? |
| [45-radar-products-test-references.md](45-radar-products-test-references.md) | Which published coordinate, geodesic and random-stream values can be used as test expectations? |
| [50-radar-products-design/](50-radar-products-design/00-radar-products-design-index.md) | How is the library built, module by module? |
| [60-radar-products-design-review.md](60-radar-products-design-review.md) | What did the independent review of the design find, and what has to change before approval? |
| [61-radar-products-s4-code-review.md](61-radar-products-s4-code-review.md) | What did the independent review of the image geometry (S4) find, which findings hold, and what is proposed for each? |
| [62-radar-products-first-image.md](62-radar-products-first-image.md) | Does the first image of a real place show things where the map has them, how long does it take, and which brightness values change after it? |
| [63-radar-products-first-ground-request.md](63-radar-products-first-ground-request.md) | Why does the first request for ground targets take so long, and what could shorten it? |
| [64-radar-products-moving-vehicles-v2.md](64-radar-products-moving-vehicles-v2.md) | What do shadow, double reflection and vehicles from outside the scene add to a SAR image, at what cost, and in which order? |
| [65-radar-products-graphics-card-gain.md](65-radar-products-graphics-card-gain.md) | How much faster can a graphics card make a SAR image, what does the traffic cost, and which small trial decides? |
| [66-radar-products-sar-gpu-proposal.md](66-radar-products-sar-gpu-proposal.md) | Should `Sar.Gpu` be built: contents, cost, behaviour when the card fails, tests, open points? Decided on 2026-12-28: yes |
| [67-radar-products-software-card.md](67-radar-products-software-card.md) | Do ray queries work on the software device in the CI, and how do holes in the terrain behave there | done |
