# Known limits

classification: [ATTN-PUBLIC]

- **Scope:** What can the library not do, or only roughly?
- **Keywords:** limits, accuracy, missing, not supported
- **Status:** current
- **Updated:** 2026-12-23
- **Sources:** the design pages linked below

**The independent review of the code is not finished. Do not use the results for navigation, safety or the design of a radar.**

## All products

- Echo strengths and rain are invented, not measured ([choices and risks](../../agent-docs/02-forge/10-radar-products/50-radar-products-design/90-choices-and-risks.md)).
- The same inputs give the same result with the same library version and data; across systems only within a tolerance ([simulation](../../agent-docs/02-forge/10-radar-products/50-radar-products-design/40-simulation.md)).
- No downloads, no radar exchange formats, no GeoTIFF output, no graphics card.

## Real places

- Nearly all building and bridge heights are estimates ([height rules](../../agent-docs/02-forge/10-radar-products/50-radar-products-design/35-height-and-terrain-rules.md)).
- Without a ground model the ground is estimated from a 30 m surface model. It can be up to about 25 m too low on steep wooded hills, is too high under cover taller than 25 m, and is assumed deep in a large wood. A ground model removes all of this ([height rules](../../agent-docs/02-forge/10-radar-products/50-radar-products-design/35-height-and-terrain-rules.md)).
- That estimate is rough, in towns above all ([data sources](../../agent-docs/02-forge/10-radar-products/50-radar-products-design/30-data-sources.md)).
- Elevation models have no vertical walls. One terrain source serves a whole scene. The sea lies at height 0.
- Folders with thousands of elevation files are not measured.
- Two questions about the ODbL are open ([licence questions](../../agent-docs/02-forge/10-radar-products/50-radar-products-design/90-choices-and-risks.md#open-licence-questions)).
- The licence of one package, OsmSharp, is contradictory: some of its source files name the GPL ([notices](../../THIRD-PARTY-NOTICES.md#osmsharp)).

## SAR

([imaging](../../agent-docs/02-forge/10-radar-products/50-radar-products-design/50-sar-pipeline.md), [image formation](../../agent-docs/02-forge/10-radar-products/50-radar-products-design/55-sar-image-formation.md))

- Moving vehicles are missing; parked cars are there.
- Things narrower than half a pixel along the flight path can be missed.
- No partly transparent trees, no more than two reflections.
- The image is made from a straight, level path at right angles to the view.
- One image reaches at most 14 km from its anchor to each corner.

## Ppi, weather and MTI

([design](../../agent-docs/02-forge/10-radar-products/50-radar-products-design/60-weather-mti-ppi.md))

- A wide ground picture has no bridges, and has towns as areas of one height, 5 m. Buildings outside mapped built-up land are missing, and woods on a ground model hide nothing.
- Mountains do not block the weather beam, and rain does not weaken it.
- Tracks come from the simulation and are exact. There is no tracker.
- A wide ground picture takes long: first picture 26 s, the same again 16 s, at most 2.2 GB of memory (full circle to 50 km, blocks of 50 m, real data, Intel Core i7-12700K, Windows 11, shared with other work, measured 2026-12-23). Sorting the map comes once on top. A radar that has moved needs the time of a repeat or more, because the scene is built anew for each place.
- A scan is one moment; the turning of the antenna is not simulated.
- The first request for ground or maritime targets in a wide area can be refused once ([ask again](80-web-backend.md#ask-again)).
