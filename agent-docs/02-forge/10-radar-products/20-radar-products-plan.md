# Forge plan: radar products

classification: [ATTN-PUBLIC]

- **Scope:** Which steps lead to the first working modules, and when is each one done?
- **Keywords:** plan, steps, research, design, first SAR image, modules, acceptance checks, deliverables
- **Status:** forge: active
- **Updated:** 2026-12-23
- **Sources:** [requirements](../../../docs/02-requirements.md); owner decision of 2026-12-22 on the four steps

## Order

Steps 1 and 2 overlap: the design starts with what research does not decide. No module code is written before the design is approved. The owner has delegated that approval, and the other project decisions, to a representative (2026-12-22); "owner approval" below and in `AGENTS.md` includes it. After that, steps 3 and 4 may overlap.

## Step 1: research (Researcher)

Three notes in this folder, each delivered as soon as it is ready, in this order. Every fact carries a source: publisher, title and version, link, date read. State what was not found or stays uncertain. Each note ends with recommendations for the design, marked as proposed.

**`41-radar-products-data-sources.md`: which map, elevation and building data can the library use, and what does each licence require?**

- OSM: what the Open Database License requires for each thing the library or its user produces or passes on: a SAR image, a PPI picture, MTI plots and tracks on OSM roads, a cached extract, and an extract merged with another source. Separate produced works from derivative databases, and give the exact attribution.
- OSM: ways to obtain the data (public query service, regional extracts, own import), with usage limits, sizes and formats. The tags for building height, levels, roof shape, bridges, streets, trees, car parks and wind turbines, and how they are defined.
- Elevation: Copernicus GLO-30 as a worldwide source, and the 1 m ground model (DGM1) of the Baden-Württemberg survey office (LGL) for the test place. For each: licence, commercial use, attribution, surface or ground model, resolution, vertical and horizontal reference, format, tiling, access. Name other worldwide ground models and whether commercial use is free.
- Buildings: the LGL 3D building model (LoD2) as an optional height source, on the same points, and whether combining it with OSM triggers a share-alike duty.
- Height estimates where OSM has none: published methods and their errors.

**`42-radar-products-sar-geometry.md`: which geometry and signal effects must a simulated SAR image show, and by which formulas?**

- Slant and ground range, incidence and grazing angle, foreshortening, layover, shadow length, double bounce at walls, azimuth and range resolution, pixel spacing, and the usual display orientation.
- The formulas with defined symbols, and one worked example per formula with its numbers, usable as a test.
- Speckle: the usual statistical model for single-look and multi-look images. Noise floor and the usual display scaling.
- Simplified reflection: published backscatter values or ranges by surface type (asphalt, concrete, roofs, metal, vegetation, bare soil, water) with band, polarisation and incidence angle.
- Published approaches to simulating SAR images by ray tracing or rasterisation, compared by effects covered, cost and complexity.
- Typical values for airborne imaging radars: altitude, range, resolution, swath.

**`43-radar-products-radar-formats.md`: what do realistic radar outputs contain, and which formats should the library be able to feed?**

- Publicly released specifications only: ASTERIX categories for plots, tracks and weather, STANAG 4607 for ground moving targets, and common SAR image formats. For each: publisher, version, terms of use, the fields that matter here, units and value ranges.
- What a plot and a track carry in practice, and typical accuracy, revisit time, detection probability and minimum detectable speed for air, ground and maritime modes.
- How the weather requirement (spokes, blocks, values 0 to 1023) relates to usual weather radar data.
- Recommendation: neutral types in the library with format writers as optional additions, or a different approach, with reasons.

**Done when** the three notes are merged, their licence claims have been checked against the publishers' own pages by the Orchestrator, and open owner choices are listed.

## Step 2: design (Lead Engineer)

**`50-radar-products-design/`: how is the library built, module by module?** It covers:

- the module map: each module's job, public API and allowed dependencies, and how each one is used on its own;
- shared types: coordinate frames, units, sectors, polygons, spokes, plots and tracks, and image results with their metadata;
- data sources as replaceable parts: map, elevation and building heights, with caching, licence and attribution carried along with the data, and each height marked as tagged or estimated. Estimates use the floor count first, then building type and footprint. The first version takes buildings from OSM only, with room for a further height source. Elevation: LGL DGM1 for the test place and Copernicus GLO-30 worldwide, once both licences are confirmed;
- the request inputs, interpreted in one place. SAR takes its area from a geographic centre point with a swath width, from a slant range (to the centre of the swath) with a swath width (on the ground), or from a four-point polygon. Without a length along the flight path the area is square. If a point and a slant range are both given, the point wins, and the result reports the calculated range and the difference. MTI, weather and PPI use the sector's centre direction with its stated reference, the sector angle as the opening of the whole sector, and the sector beam width as the width of the single beam, with range limits where given;
- the simulation: a radius per aircraft, overlapping radii, time steps, repeatable results from a seed, and use by concurrent requests;
- SAR: the chain from polygon to image, the ray-tracing interface shaped for a processor version first and a graphics-card version later, the reflection model, speckle, output formats and cost estimates, with the hook for moving vehicles (step 5): target velocities and the aircraft's motion during the exposure;
- weather, MTI and PPI: the models, sampling a sector, and the exact result types;
- use from a C# backend: registration, cancellation, streaming of large results and errors;
- target framework, package layout, third-party packages with licences, and support for Windows and Linux;
- testing: reference cases with known answers, repeatability checks and performance measurement;
- a build order for steps 3 and 4 in slices, each with files, interfaces and a done-check;
- a milestone plan with a check for each milestone, and the criteria for a finished first version;
- rejected alternatives with reasons, risks, and the choices left to the owner, each with options and a recommendation.

**Done when** an independent review has no open blocking findings and the owner has approved the design.

## Step 3: first SAR image (Lead Engineer)

One real city block in Friedrichshafen, processor only, from map data to image. The exact block is proposed to the owner together with the design.

**Done when** the image's geometry matches the worked examples of the research, the speed has been measured on a named configuration, and the owner has accepted the look.

## Step 4: other modules (mostly Senior Developer)

World, Weather, Mti and Ppi, plus the demo program, in the slices set by the approved design.

**Done when** each module works on its own, its tests pass on Windows and Linux, and the demo program shows its output.

## Step 5: moving vehicles in SAR images

Required before the project counts as finished. The simulated vehicles that MTI reports also appear in SAR images, displaced or smeared by their motion. This step needs the first SAR image (step 3) and the ground vehicles of World (step 4).

**Done when** a vehicle with known speed and direction appears at the calculated displacement and with the calculated smear, a standing vehicle appears in its true place, and a SAR image and an MTI scan of the same moment use the same vehicles.

## Step 6: graphics-card version

Required before the project counts as finished. It follows version `0.1.0` (steps 3 and 4) and step 5, and plugs into the ray-tracing interface. The processor version stays and is used where no suitable card exists.

Its research is done early, in parallel with step 2, so that the interface is checked before it is frozen: **`44-radar-products-graphics-card.md`: which technology can run the ray tracing on a graphics card from C#, and does the designed interface fit it?**

**Done when** its image of the test block matches the processor version within a stated tolerance, and it is faster on a named configuration by the numbers of milestone M7 ([page 85](50-radar-products-design/85-build-order.md#milestones)).
