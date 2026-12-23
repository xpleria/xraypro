# Known limits

classification: [ATTN-PUBLIC]

- **Scope:** What can the library not do, or only roughly?
- **Keywords:** limits, accuracy, missing, not supported
- **Status:** current
- **Updated:** 2026-12-23
- **Sources:** `src/`, the module pages of this folder

**The independent review of the code is not finished. Do not use the results for navigation, safety or the design of a radar.**

## All products

- Echo strengths and rain are invented, not measured.
- The same inputs give the same result with the same library version and data. Between Windows and Linux results can differ slightly; how much is not measured.
- No downloads, no radar exchange formats, no GeoTIFF output, no graphics card.

## Real places

- Nearly all building and bridge heights are estimates.
- Without a ground model the ground is estimated from a 30 m surface model. It can be up to about 25 m too low on steep wooded hills, is too high under cover taller than 25 m, and is assumed deep in a large wood. A ground model removes all of this.
- That estimate is rough, in towns above all.
- Elevation models have no vertical walls. One terrain source serves a whole scene. The sea lies at height 0.
- The ground estimate is compared with a ground model at one real place only. Coasts, lakes, bridges and buildings made of parts are tested with made-up map data, not against reality.
- Folders with thousands of elevation files are not measured.
- Two questions about the ODbL, the licence of OpenStreetMap, are open: how exported MTI tracks and raw Ppi spokes are classed, and whether the published height and bridge rules are enough for public images (section 4.6 b). The reading is that they may be; it is not settled. [Geo](20-geo.md#duties-that-come-with-the-data) says what to avoid until then.
- The licence of one package, OsmSharp, is contradictory: some of its source files name the GPL ([notices](../../THIRD-PARTY-NOTICES.md#osmsharp)). If you cannot accept that, leave out `Geo`, the only module that uses it, and bring scenes and maps of your own through the interfaces of `Core`.

## SAR

- Moving vehicles are missing; parked cars are there.
- Things narrower than half a pixel along the flight path can be missed.
- No partly transparent trees, no more than two reflections.
- The image is made from a straight, level path at right angles to the view.
- One image reaches at most 14 km from its anchor to each corner; in a series, every image from the point of the first.

## Ppi, weather and MTI

- **An extract ends along a border that is no rectangle;** beyond it there are heights but no map, which looks like empty land. From a circle of 10 km radius (about 300 km²) on, the report then says how much of the area has no map data. **A smaller picture is never checked.** Take an extract that reaches beyond the area.
- That notice is an estimate, and its limit comes from one extract. It is not given below 3 %, a large lake or wood that reaches over the border hides a part of the gap, and moving targets on the ground are simply missing there.
- A close picture has only the buildings on the map: a town whose buildings nobody has mapped looks like open ground.
- A wide ground picture leaves out the roads, railways, bridges, trees and cars of the map. On a ground model it has towns as areas of one height, 5 m; buildings outside mapped built-up land are missing, and woods hide nothing. A surface model is taken as it is, roofs and trees included.
- Mountains do not block the weather beam, and rain does not weaken it.
- Tracks come from the simulation and are exact. There is no tracker.
- Very far away, a ridge can fail to hide an MTI target: the line of sight is up to 16 m too high at 400 km and 75 m at 1,000 km.
- A wide ground picture takes long: first picture 26 s, the same again 16 s, at most 2.2 GB of memory (full circle to 50 km, blocks of 50 m, real data, Intel Core i7-12700K, Windows 11, shared with other work, measured 2026-12-23). Sorting the map comes once on top. A radar that has moved needs the time of a repeat or more, because the scene is built anew for each place.
- A scan is one moment; the turning of the antenna is not simulated.
- The first request for ground or maritime targets in a wide area can be refused once ([ask again](80-web-backend.md#ask-again)).
