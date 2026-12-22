# Rules for heights, roofs, bridges, water and terrain

classification: [ATTN-PUBLIC]

- **Scope:** By which fixed rules does the library fill in heights and shapes that the map does not give?
- **Keywords:** height rule, floor height, roof allowance, building type, footprint, bridge deck, clearance, road width, water level, no-data, coverage, ground estimate
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [note 41](../41-radar-products-data-sources.md); [progress, "Findings that shape the design"](../30-radar-products-progress.md); OpenStreetMap wiki, linked in place, read 2026-12-22

The order of the height rule (tag, floor count, type and footprint) is decided. Everything else is proposed. Values marked **start value** have no source; the slices in [85-build-order.md](85-build-order.md) check them.

## Principles

- No rule looks at the requested area. Each uses the whole object or a fixed tile, so neighbouring images agree (see [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md)).
- Each rule uses only map data, the terrain and the tables on this page. **No rule uses a seed**, so a town looks the same in every simulation.
- There is no random variation. It would look like knowledge the library does not have.
- Each rule has a name and a version, written into `Sourced<T>.Method`. Changing a table value makes a new version.
- This page is written so that others can repeat the result. That is what the open licence question on ODbL section 4.6(b) needs.

## Building height: `height/1`

If a building has `building:part` areas, the parts are drawn and the outline is not, as [Simple 3D Buildings](https://wiki.openstreetmap.org/wiki/Simple_3D_Buildings) defines. A part without a building type takes that of its outline. The steps run for each building or part.

**Step 1: tagged height.** `height` is the total, roof included.

- Accepted: a number, a number with `m`, or feet and inches as `12'6"`. Anything else is ignored and counted in a notice, never guessed.
- Limits: above 0 and at most 1,000 m, and more than `min_height`.

**Step 2: floor count.** `building:levels` counts floors above ground without the roof.

> height = levels x floor height + roof height

- Accepted: whole numbers from 1 to 200. The wiki calls fractions [not valid](https://wiki.openstreetmap.org/wiki/Key:building:levels); they fall through to step 3.

| Type group | `building` values | Floor height | Basis |
| --- | --- | --- | --- |
| Living | `house`, `detached`, `semidetached_house`, `terrace`, `residential`, `apartments`, `dormitory`, `farm` | 3.0 m | Default floor height that the OSM wiki gives for `building:levels` |
| Public and commercial | `office`, `commercial`, `retail`, `supermarket`, `school`, `university`, `hospital`, `hotel`, `public`, `civic`, `government`, `train_station` | 3.5 m | Multiplier for commercial and public buildings in the GIScience 2023 paper cited in note 41 |
| All others, and `yes` | | 3.0 m | As living |

**Step 3: type and footprint.** The same formula with an assumed floor count, or a fixed total height. All are start values.

| Type | Footprint | Assumed |
| --- | --- | --- |
| `garage`, `garages`, `carport`, `shed`, `hut`, `kiosk`, or any untyped building | up to 30 m² | 1 floor, flat roof |
| `apartments`, `dormitory` | any | 4 floors |
| Other living types | any | 2 floors |
| `retail`, `supermarket` | any | 1 floor of 5 m |
| Other public and commercial types | any | 3 floors |
| `industrial`, `warehouse`, `hangar` | any | 8 m in total, flat roof |
| `church`, `cathedral`, `chapel` | any | 15 m in total |
| `yes` or unknown | over 30 to 400 m² | 2 floors |
| `yes` or unknown | over 400 m² | 3 floors |

`min_height`, or `building:min_level` times the floor height, raises the underside of a part.

### Roof

| Case | Shape | Roof height |
| --- | --- | --- |
| `roof:shape` tagged | As tagged, if supported: flat, gabled, hipped, pyramidal, skillion; others become the nearest of these, with origin `Estimated` | `roof:height`; else from `roof:angle`; else `roof:levels` x 3.0 m; else from 35 degrees (start value) |
| Not tagged; living type or untyped, 30 to 400 m² | Gabled, ridge along the longer side | From 35 degrees |
| Not tagged, all others | Flat | 0 |

- From an angle: half the shorter side of the smallest enclosing rectangle times the tangent, between 1 and 6 m.
- With a tagged `height`, the roof lies inside the total. It takes at most half of it.

### Worked examples, used as tests

| Input | Calculation | Height | Origin |
| --- | --- | --- | --- |
| `height=12.5`, `building:levels=3` | The tag wins | 12.50 m | `Tagged` |
| `house`, 10 x 14 m, 3 levels | 3 x 3.0 + 5 x tan 35° | 12.50 m | `DerivedFromLevels` |
| `house`, 10 x 14 m, no levels | 2 x 3.0 + 5 x tan 35° | 9.50 m | `Estimated` |
| `office`, 20 x 30 m, 4 levels | 4 x 3.5 | 14.00 m | `DerivedFromLevels` |
| `yes`, 5 x 5 m | 1 x 3.0 | 3.00 m | `Estimated` |

### How the error is found

1. **Step 3 against step 2:** hide the level count of the 769 buildings at the test place that have one, estimate, and compare. This needs no further data source.
2. **Step 2 against reality:** compare with a sample of the state survey's 3D building model, used only for measuring. No value from it enters the library or a product.
3. Record signed error, mean absolute error and 90th percentile by type group. Only then does `StandardError` get a value; until then it is empty.

If a type group is off by more than 1 m on average, its table value changes and the rule becomes `height/2`.

## Bridges: `bridge/1`

Position and course come from the map. Heights are hardly ever mapped, and a ground model usually leaves the bridge out, so the deck must be built.

- **Course:** the mapped line of the road or railway with `bridge=*`, widened to the way's width, or the outline of `man_made=bridge` where mapped. Ways that continue each other on a bridge form one deck.
- **Ends:** ground height where the bridge begins and ends.
- **Deck height:** a straight line between the ends. Where it comes closer than the clearance to what it crosses, the deck rises in a parabola that is highest there and meets the ends.
- **Clearance (start values):** 4.5 m above a road, 6 m above a railway, 3 m above water, 2.5 m above a path. `layer` decides what is above what; it is an order, not a height. On a further level the clearance counts from the deck below.
- **Thickness (start value):** 1 m. No piers, arches or cables.
- Deck heights carry the origin `Estimated` and the method `bridge/1`. A notice gives the number of decks with estimated height.

Example, used as a test: a bridge 60 m long between ends at 400.0 m crosses a road at 399.0 m in the middle. The underside needs 403.5 m, so the deck's top rises to 404.5 m there.

## Roads and surfaces on the terrain

Roads, water and land cover do not change the shape of the terrain, except for water levels. They give it a **surface class**.

- **Road width:** `width`; else `lanes` x 3.25 m; else by road class, from 12 m for a motorway carriageway to 2 m for a path. All but the tag are start values with origin `Estimated`.
- **Order where areas overlap**, the later one wins: land cover, water, squares and car parks, railways, roads. Bridges are not part of this; they are bodies of their own in `Scene.Bridges`.
- **Unmapped ground** has the class `UnknownGround`, not a guess.
- `Surfaces` in the scene is a list of areas in this order. `Sar` turns it into a grid of class numbers, one byte per cell; the class of a hit on the terrain is read from there. `Ppi` does the same with its own cell size.

## Elevation coverage, gaps and water

A source rarely covers a rectangle completely. Ground models end at the shore or at a state border, and the test block lies on a lake. So each cell of an `ElevationGrid` is **valid** or **no data**, and "covers the area" has a definition:

> A source covers a scene if every cell of the requested area that is not mapped as water is valid, after filling gaps of at most 5 m width.

The requested area is the image rectangle or the sector. The margins around it do not count. In detail:

1. **Water is taken out first.** Water areas come from the map, so missing data on a lake never rejects a source.
2. **Level of standing water** (lake, pond, basin, harbour, sea): the 10th percentile of the valid ground heights within 10 m of the shoreline (start values). The low percentile avoids quay walls. All of the water body's shore counts as far as the source has data, not only the part in the requested area, so neighbouring images get the same level. It is calculated once per water body and source. The same level applies to the whole water body, also where the source has data for it. Origin: `Estimated`, notice `water.level-estimated`.
3. **Rivers:** valid cells keep their height; missing ones are interpolated from the nearest valid cells along the banks.
4. **Small gaps on land,** up to 5 m wide, are interpolated.
5. **Missing land in the margins** continues the nearest valid height, with the notice `terrain.margin-filled` and the share of filled cells.
6. **Otherwise** the next source in the list is tried for the whole scene, with the notice `terrain.fallback`. If none is left, the request fails with `DataUnavailableException`.

An application that must not fall back names the source with `RequiredElevationSource`; the request then fails instead. The test block does that with DGM1.

A water body may be cut off at the edge of a map extract. Its outline is then closed along the extract's edge. Whether the extract for the test place contains the lake completely is checked in the first map slice.

## Ground from a surface model: `ground/1`

For places with only a surface model:

1. Mark cells that buildings or woodland touch, and their direct neighbours.
2. For each marked cell take the 20th percentile of the unmarked cells within 5 cells; widen the search until at least 8 are found, up to 20 cells (start values). If there are still fewer, use those found; if there are none, the cell keeps its height and is counted in the notice.
3. Smooth the seam over 2 cells. Never raise a cell above its original height.
4. Work in fixed tiles of the source's own grid with a margin of 22 cells, the farthest reach of steps 2 and 3. The result then does not depend on the requested area.

Published filters for laser scans work on dense points and expect bare ground between buildings; a 30 m grid does not show that. A trained correction was not considered for the first version: the known worldwide result of that kind excludes commercial use (note 41).

**Test of the error:** at the test place both a ground model and the worldwide surface model exist. The estimate is compared with the ground model after removing the constant difference between the two height datums. The measured error goes into the notice text.
