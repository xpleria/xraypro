# Rules for heights, roofs, bridges, water and terrain

classification: [ATTN-PUBLIC]

- **Scope:** By which fixed rules does the library fill in heights and shapes that the map does not give?
- **Keywords:** height rule, floor height, roof allowance, building type, footprint, bridge deck, clearance, road width, water level, no-data, coverage, ground estimate
- **Status:** forge: active
- **Updated:** 2026-12-23
- **Sources:** [note 41](../41-radar-products-data-sources.md); [progress, "Findings that shape the design"](../30-radar-products-progress.md); OpenStreetMap wiki, linked in place, read 2026-12-22

Approved on 2026-12-22. Values marked **start value** have no source; the slices in [85-build-order.md](85-build-order.md) check them.

## Principles

- No rule looks at the requested area. Each uses the whole object or a fixed tile, so neighbouring images agree (see [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md)).
- Each rule uses only map data, the terrain and the tables on this page. **No rule uses a seed**, so a town looks the same in every simulation.
- There is no random variation. It would look like knowledge the library does not have.
- Each rule has a name and a version, written into `Sourced<T>.Method`. Changing a table value makes a new version.
- This page is written so that others can repeat the result. That is what the open licence question on ODbL section 4.6(b) needs.

## Building height: `height/1`

If the `building:part` areas of a building cover at least 90 % of its outline seen from above (holes taken off, overlaps counted once, measured along 256 lines), the parts are drawn and the outline is not, as [Simple 3D Buildings](https://wiki.openstreetmap.org/wiki/Simple_3D_Buildings) defines. Mappers often enter a single part, so where they cover less, the outline is drawn as well and the parts stand in it or rise above it. Its `height` may then mean the highest part: if it is not lower than the top of that part, the outline takes its `building:levels`, and without them the estimate for its kind and size, but not more than its `height`. A part without a building type takes that of its outline. Counted on 2026-12-23: of the 2,851 buildings with parts in the map extract, 734 (26 %) are covered by less than 90 %; at the test place 11 of 13. The steps run for each building or part.

**Step 1: tagged height.** `height` is the total, roof included.

- Accepted: a number, a number with `m`, or feet and inches as `12'6"`. Anything else is ignored and counted in a notice, never guessed.
- Limits: above 0 and at most 1,000 m, and more than `min_height`.
- **If the underside comes from `building:min_level`** and is not below the tagged height, the height wins: the underside becomes the height minus one floor, at least 0, with origin `Estimated`, and a notice counts it.

**Step 2: floor count.** `building:levels` counts floors above ground without the roof.

> height = levels x floor height + roof height

- Accepted: whole numbers from 1 to 200. The wiki calls fractions [not valid](https://wiki.openstreetmap.org/wiki/Key:building:levels); they fall through to step 3.

| Type group | `building` values | Floor height | Basis |
| --- | --- | --- | --- |
| Living | `house`, `detached`, `semidetached_house`, `terrace`, `residential`, `apartments`, `dormitory`, `farm` | 3.0 m | Default floor height that the OSM wiki gives for `building:levels` |
| Public and commercial | `office`, `commercial`, `retail`, `supermarket`, `school`, `university`, `hospital`, `hotel`, `public`, `civic`, `government`, `train_station` | 3.5 m | Multiplier for commercial and public buildings in the GIScience 2023 paper cited in note 41 |
| All others, and `yes` | | 3.0 m | As living |

**Step 3: type and footprint.** The same formula with an assumed floor count, or a fixed total height. All are start values. **The first row that fits counts**, and the last three take everything that is left, so there is no gap.

| Type | Footprint | Assumed |
| --- | --- | --- |
| `garage`, `garages`, `carport`, `shed`, `hut`, `kiosk` | any | 1 floor, flat roof |
| `apartments`, `dormitory` | any | 4 floors |
| Other living types | any | 2 floors |
| `retail`, `supermarket` | any | 1 floor of 5 m |
| Other public and commercial types | any | 3 floors |
| `industrial`, `warehouse`, `hangar` | any | 8 m in total, flat roof |
| `church`, `cathedral`, `chapel` | any | 15 m in total |
| Windmill mapped as an area | any | 15 m in total |
| Everything else, and `yes` | up to and including 30 m² | 1 floor, flat roof |
| Everything else, and `yes` | over 30, up to and including 400 m² | 2 floors |
| Everything else, and `yes` | over 400 m² | 3 floors |

**No floor above ground.** `building:levels` counts floors above ground without the roof ([OSM wiki](https://wiki.openstreetmap.org/wiki/Key:building:levels)), so 0 is a value. A tagged `height` comes first. Otherwise: with a tagged roof (a pitched `roof:shape`, or without a shape `roof:height`, `roof:angle` or `roof:levels` above 0) the walls are 0 m and the roof starts at the ground; else with `building:levels:underground` above 0 the building lies in the ground, is left out and counted in a notice; else the tag counts as not set.

**Raised parts.** `min_height`, or else `building:min_level` times the floor height, is the underside of a part above the base of its building. The part ends there; its walls do not continue to the ground, and rays pass below it. If step 2 or 3 gives a top that is not above the underside, the top is the underside plus one floor, with origin `Estimated`.

### Roof

| Case | Shape | Roof height |
| --- | --- | --- |
| `roof:shape` tagged | As tagged, if supported: flat, gabled, hipped, pyramidal, skillion; others become the nearest of these, with origin `Estimated` | `roof:height`; else from `roof:angle`; else `roof:levels` above 0 x 3.0 m; else from 35 degrees (start value). Flat: 0. `roof:height=0` is a value: the roof is flat, whatever its shape tag says. `roof:levels=0` only says that nobody can stand under the roof, so it gives no height and the next rule applies |
| No shape, but `roof:height`, `roof:angle` or `roof:levels` above 0 | Gabled, ridge along the longer side, origin `Estimated` | From that tag, in the same order |
| Not tagged; living type or last group of the table, over 30 to 400 m² | Gabled, ridge along the longer side | From 35 degrees |
| Not tagged, all others | Flat | 0 |

- **Direction:** `roof:direction` is the azimuth towards which a skillion roof falls, or one of the two slopes of a gabled or hipped roof. Without it the slopes run across the shorter side of the smallest enclosing rectangle, and a skillion roof falls towards the side whose azimuth is at least 89 and below 269 degrees (start value). These ends keep away from 90 and 270, where the turn between two scenes' frames could change the side.
- **Several smallest rectangles:** many outlines have two of the same area, and a square has two directions. Areas and sides that differ by less than a part of 0.0003 count as equal; between two scenes' frames the ratio of two areas moved by up to 0.0002 on 1,704 real outlines. The rectangle with the shortest side counts, then the direction that comes first counter-clockwise from the outline's first side in the map's order. So rounding in a scene's frame does not choose. The height and the direction of a roof use the same rectangle.
- **Outlines that are not rectangles:** the slopes rise from the sides of the smallest enclosing rectangle. If the highest point inside the outline then stays below the top, as with a pyramidal roof on an L-shaped house, all heights above the eaves are stretched by one factor until it reaches the top. The top of a building is what its shadow is measured by.
- From an angle: half the shorter side of the smallest enclosing rectangle times the tangent. A tagged angle must lie above 0 and below 80 degrees.
- **Tagged values win,** also over "flat roof" in the table of step 3: a garage with `roof:shape=gabled` gets a gabled roof. A tagged roof height or angle is limited only by the building: with a tagged `height`, the roof can take at most all of it above the underside.
- **Assumed roofs are cautious:** between 1 and 6 m, and within a tagged `height` at most half of it.
- A tag that contradicts another, such as a flat roof with a height, is ignored and counted in a notice. The shape counts.

### Worked examples, used as tests

| Input | Calculation | Height | Origin |
| --- | --- | --- | --- |
| `height=12.5`, `building:levels=3` | The tag wins | 12.50 m | `Tagged` |
| `house`, 10 x 14 m, 3 levels | 3 x 3.0 + 5 x tan 35° | 12.50 m | `DerivedFromLevels` |
| `house`, 10 x 14 m, no levels | 2 x 3.0 + 5 x tan 35° | 9.50 m | `Estimated` |
| `office`, 20 x 30 m, 4 levels | 4 x 3.5 | 14.00 m | `DerivedFromLevels` |
| `yes`, 5 x 5 m | 1 x 3.0 | 3.00 m | `Estimated` |
| `garage`, 6 x 10 m | 1 x 3.0, flat although over 30 m² | 3.00 m | `Estimated` |
| `house`, 10 x 14 m, 2 levels, `roof:height=4`, no shape | 2 x 3.0 + 4, gabled | 10.00 m | `DerivedFromLevels` |
| `height=10`, `roof:shape=gabled`, `roof:height=7` | The tag wins; roof 7 m, walls 3 m | 10.00 m | `Tagged` |
| Part with `min_height=6`, `height=9` | Body from 6 to 9 m; rays pass below | 9.00 m | `Tagged` |

### How the error is found

1. **Step 3 against step 2:** hide the level count of the 769 buildings at the test place that have one, estimate, and compare. This needs no further data source.
2. **Step 2 against reality:** compare with a sample of the state survey's 3D building model, used only for measuring. No value from it enters the library or a product.
3. Record signed error, mean absolute error and 90th percentile by type group. Only then does `StandardError` get a value; until then it is empty.

If a type group is off by more than 1 m on average, its table value changes and the rule becomes `height/2`.

## Bridges: `bridge/1`

Position and course come from the map. Heights are hardly ever mapped, and a ground model usually leaves the bridge out, so the deck must be built.

- **Course:** the mapped line of the road or railway with `bridge=*`, widened to the way's width, or the outline of `man_made=bridge` where mapped. An outline without a way marked as a bridge is left out and counted in a notice, because its course and its ends are not known. Ways that continue each other on a bridge form one deck, see below.
- **Ends:** ground height where the bridge begins and ends. A mapped end often lies on the slope of the embankment: if the ground within 10 m outward along the continuing way is more than 0.3 m above it, the deck is lengthened to the highest of that ground and ends at that height. **The continuing way** is of the same kind (road, railway, tram), neither bridge nor tunnel, and turns at most 45 degrees at the end of the deck (start value); of several the one that turns least, then the smaller id. A deck that is not a path (footway, path, steps, cycleway, bridleway, pedestrian) does not continue along a path; a path continues along any road. A mapped height is counted from the ground at the ends as mapped.
- **A bridge in several pieces.** Bridge ways of the same kind that share an end node, with no way of that kind on the ground there, are one deck: one line, one profile, ends on the ground only at the two outer ends. Where three or more meet, the two that continue straightest are joined. Each way keeps its own id, width and part of the profile; the layer of the whole is the highest of its ways.
- **An end on the middle of another deck** takes the height of that deck there and is not lengthened. The other deck is calculated first; where decks end on each other in a circle, the smaller id goes first and its end stands on the ground.
- **Mapped values first.** `height` on the outline of `man_made=bridge` is the top of the deck at the crossings, or in the middle if nothing is crossed, counted as for a building; origin `Tagged`. `maxheight:physical` on the way below replaces the assumed clearance of that crossing. The legal `maxheight` is not used, because it is lower than the real clearance by an unknown amount. If a mapped deck leaves less room than the clearance, the map wins and a notice counts it. **The line of a mapped deck:** level at the mapped height from the first crossing to the last, or at the middle point if nothing is crossed, and straight from there to the ground height at both ends.
- **A deck can be too steep,** because a mapped height, the ground at its ends or the deck it ends on wins over the greatest slope. A branch is the plain case: its host is calculated first and does not give way. The notice `bridge.steep` counts the decks steeper than the greatest slope of their kind.
- **A mapped height on one of several pieces** holds over that way, from its crossings (or its middle) to the joints with the other pieces.
- **Deck height, otherwise:** like a **taut line over supports**. Each end is a support at ground height. Each crossing is a support over the full width of what it crosses, at the lowest height that leaves the clearance. The deck is the lowest line over all supports that nowhere sags (their upper convex hull). So every clearance is met, any number of crossings works, and the highest point is at a crossing, never between two of them.
- **Greatest slope (start values):** 3 percent for railways and trams, 10 for roads, 20 for paths. The clearance is only assumed, the ground at the ends is measured: a support is lowered until the deck keeps this slope from both ends, but never below the straight line between them. Mapped heights, `maxheight:physical` and lower decks are never lowered. A notice counts the decks with less than the assumed clearance.
- **Crossing at an end:** if a crossed way with `maxheight:physical` or a lower deck reaches under the end itself, the end is lifted as far as needed. The step to the road is counted in the notice `bridge.step`.
- **Clearance (start values):** 4.5 m above a road, 6 m above a railway, 3 m above water, 2.5 m above a path. Rivers and canals count also where only their line is mapped. Lines of streams and ditches need none, otherwise a road would get a hump at every brook. `layer` decides what is above what; it is an order, not a height. Without the tag a bridge has layer 1 and everything else 0. Decks are built from the lowest layer up, and on a further level the clearance counts from the deck below. What counts is the highest ground on the **centre line** of the lower way below the deck; for water its level, or the lowest ground there if it has none; for a lower deck its **highest point**. Ways on the same layer and ways in tunnels need none.
- **What a deck depends on** is loaded whole, also outside the area: the ways it is joined with and the decks it ends on, the outline it lies in with all bridges there, and every lower bridge it crosses, with what that one depends on.
- **Thickness (start value):** 1 m. Where the underside would reach what lies below, the deck is as thin as the room, down to 0.3 m. No piers, arches or cables.
- Calculated deck heights carry the origin `Estimated` and the method `bridge/1`. A notice gives the number of decks with estimated height.

Examples, used as tests. A bridge 60 m long between ends at 400.0 m; the road below is 10 m wide and lies at 399.0 m. The full clearance needs a top of 404.5 m. With `maxheight:physical=4.5` on the road below it is kept; with the assumed clearance the 10 percent of a road deck limit it.

| Crossing | Clearance mapped | Clearance assumed, road deck |
| --- | --- | --- |
| In the middle, 25 to 35 m | 404.5 m from 25 to 35 m, falling in straight lines to both ends | straight from both ends to 403.0 m in the middle |
| At a quarter, 10 to 20 m | 404.5 m from 10 to 20 m; 403.38 m in the middle of the bridge; 400.0 m at the end | 401.0 m at 10 m, 402.0 m at 20 m, 401.5 m in the middle |
| Two: 10 to 20 m needing 404.5 m, 35 to 45 m needing 406.5 m | 404.5 m at 10 m, rising straight to 406.5 m at 35 m, level to 45 m | 401.0 m at 10 m, 402.0 m at 20 m, 402.5 m at 35 m, 401.5 m at 45 m |

One parabola between the ends was the first proposal and is dropped. It always peaks in the middle: to leave the clearance at a quarter of the bridge, it would rise to 406.0 m there. The straight pieces have visible kinks, which a real bridge would round off.

## Roads and surfaces on the terrain

**Direction of traffic** (`MapWay.Direction`): `oneway` = `yes`, `true`, `1` is along the line, `-1`, `reverse` against it; any other value (`no`, `reversible`, `alternating`, unknown) is both ways. Without the tag only `highway=motorway` and `junction=roundabout` are one-way, along the line.

Roads, water and land cover do not change the shape of the terrain, except for water levels. They give it a **surface class**.

- **Width of a way:** `width`; else `lanes` x 3.25 m; else by class from the table. All but the tag are start values with origin `Estimated`.

| Class (`highway`, `railway`) | Width |
| --- | --- |
| `motorway`, per carriageway | 12 m |
| `trunk`, per carriageway | 10 m |
| `primary` | 8 m |
| `secondary` | 7 m |
| `tertiary` | 6.5 m |
| `unclassified`, `residential` | 5.5 m |
| `living_street`, `pedestrian`, all `*_link` | 5 m |
| `service`, and every class not listed | 4 m |
| `track` | 3 m |
| `cycleway` | 2.5 m |
| `footway`, `path`, `steps`, `bridleway` | 2 m |
| Railway, per track | 4 m |
| Tram, per track | 3 m |

- **Order where areas overlap**, the later one wins: land cover, water, squares and car parks, railways, roads. Bridges are not part of this; they are bodies of their own in `Scene.Bridges`. The top of a deck has the class that its way would have on the ground.
- **Unmapped ground** has the class `UnknownGround`, not a guess.
- `Surfaces` in the scene is a list of areas in this order. `Sar` turns it into a grid of class numbers, one byte per cell; the class of a hit on the terrain is read from there. `Ppi` does the same with its own cell size.

## Built-up areas instead of buildings

Only for a request with `Objects = AsAreas` (see [20-shared-types.md](20-shared-types.md)). Mapped areas of the kinds `residential`, `commercial` and `industrial` become surfaces of the class `BuiltUp`. They lie below all other land cover, so that a park, a wood or a lake in a town is seen.

- **Height above ground: 5 m, estimated** (start value, invented). It is the same for a village and a city. A notice names it.
- Buildings outside the mapped built-up areas are missing.
- On a surface model used as it is, the area has no height of its own: the model holds the town already.
- With `Objects = Single`, the default, built-up areas are left out, as before, because the buildings are there.
- Where the ground is estimated from a surface model (`ground/2`), that estimate still reads the buildings.

## Wind turbines and windmills

The requirements name windmills among the things that match the map. The position is exact; sizes come from the tags, else from start values with origin `Estimated`.

| Object | Tags | Without tags |
| --- | --- | --- |
| Wind turbine: `power=generator` with `generator:source=wind` | `height:hub`, `rotor:diameter`; `height` as the highest point of the rotor | Hub at 100 m, rotor 80 m |
| Windmill: `man_made=windmill`, mapped as an area | As a building, `height/1`, without sails | 15 m in total |
| Windmill mapped as a point | `height` | Round tower 8 m wide, 15 m high, plus four sails |

Rotor and sails stand still, facing north, so two images agree.

## Elevation coverage, gaps and water

A source rarely covers a rectangle completely. Ground models end at the shore or at a state border, and the test block lies on a lake. So each cell of an `ElevationGrid` is **valid** or **no data**, and "covers the area" has a definition:

> A source covers a scene if every cell of the requested area that is not mapped as water is valid, after filling gaps of at most 5 m width.

The requested area is `SceneRequest.RequestedArea`: the sector, or the image rectangle with the border for turning and for the resolution filter. The margins around it do not count (see [20-shared-types.md](20-shared-types.md)). A water body without a level (see 2) counts as not covered. Coverage is judged on the cells the source answers with. For a coarse picture these are averaged blocks, so a small hole that such a picture could not show does not reject the source. All filling happens in the source's own grid and looks at the **source's data, not at the part that is loaded**. In detail:

1. **Water is taken out first.** Water areas come from the map, so missing data on a lake never rejects a source.
2. **Level of standing water** (lake, pond, basin, harbour): the 10th percentile of the valid ground heights within 10 m of the shoreline (start values). The low percentile avoids quay walls. All of the water body's shore counts as far as the source has data, not only the part in the requested area, so neighbouring images get the same level. It is calculated once per water body and source. Only cells on land count, on islands too, and the percentile is the nearest rank. The same level applies to the whole water body, also where the source has data for it. Origin: `Estimated`, notice `water.level-estimated`. If no cell within 10 m of the shoreline is valid, 50 m and then 200 m are tried; then the median of the source's own cells on the water. If there are none either, the water body has no level and its cells have no data.
   **The sea** lies at height 0 of the elevation source's datum, also where the source has data on it; no shore is read. Origin: `Estimated`, notice `water.level-estimated`, with a text that names this rule. Known limits: tides and the difference between the datum and the real sea are ignored, and a harbour mapped as its own area keeps the level of its own shore, so a small step at its mouth is possible. Where such an area and the sea overlap, the area counts, and so does a river.
   **Sea polygons** come from the coast lines, which have the land on their left. Preparing the extract joins them into one file (tile format 5; an older folder is left and the extract sorted again). While preparing, all coast points are held in memory, 16 bytes each and the lists around them. An answer reads the file line by line and holds one line at a time, the pieces inside the asked cells, and a cache of at most about 1,000,000 outline points.
   - The sea is cut at a fixed grid of 0.25°, so a place has the same polygons for every request. Cells that share an edge share its points, at multiples of 0.005°, so no gap opens between them. The grid bounds the area of a piece and the points on its edges (about 200), not the points of the coast in it, which are as mapped.
   - A line that ends inside the extract is never closed by guessing: the cell that holds the loose end is land as a whole, with the notice `water.sea-undecided`, and says nothing to its neighbours. Take an extract that reaches at least one cell (0.25°) beyond the area of interest.
   - The state of every cell of the grid over the extract's box is worked out once, while preparing, and kept with the coast lines, so it does not depend on a request. A cell with a coast line across it, or a ring inside it, is settled by it. Each other cell takes the state of the edges it shares with settled cells and passes it on, in rounds, each decided from the rounds before. Where two neighbours differ, the cell is land with the notice and passes nothing on.
   - What no settled cell reaches takes the side of the nearest coast line; if the nearest point is a loose end, it is land with the notice.
   - Known limit: where one bank of a river is missing altogether, the cell of the other bank has the sea up to its edge, and a neighbour that nothing else settles follows it.
   - An extract that states no box gets the grid over its coast lines and one cell around them.
   - An extract without a coast line has no sea; inside it the library cannot know better.
3. **Flowing water** (river, canal, stream, ditch, rapids): valid cells keep their height; missing ones take the mean of the first valid cell in each of the 8 directions of the grid, weighted by 1 / distance, up to 200 m away in the source. Without any they have no data.
4. **Small gaps on land,** up to 5 m wide, or one cell if the cells of the answer are larger than that. Without the second part, a block of 30 m on the shore with less than half of its cells valid would reject the source. The rule: a cell is filled if the run of missing cells through it, along its row or its column, is within that limit and has a height at both ends. It is interpolated in a straight line along the shorter run; of two equal ones, along the row. Water with a level counts as an end, so a narrow strip between the last land cell and the mapped shore is closed. Cells filled in this step never serve as ends.
5. **Missing land in the margins** takes the height of the nearest valid cell of the source within 1 km (start value); of two equally near ones, the one with the lower row, then column. Cells beyond that stay without data: rays pass through and hit nothing, so terrain there throws no shadow. Both are reported, with the notice `terrain.margin-filled` and the share of filled cells among all cells of the margins.
6. **Otherwise** the next source in the list is tried for the whole scene, with the notice `terrain.fallback`. A surface model that the policy does not allow, or whose ground cannot be estimated, is passed over in the same way. If none is left, the request fails with `DataUnavailableException`.

A tile source is asked for its files first: a cell of the requested area that is not water and has no file in it or within reach of the gap rule rejects the source before water levels and heights are read. This looks at places on a fixed grid of 64 x 64 and only rejects what the rule above rejects. A source is never passed over because a request is too large: a fine source that covers a wide area is still refused with `RequestTooLargeException`, since the choice of source must not depend on the size of the request.

An application that must not fall back names the source with `RequiredElevationSource`; the request then fails instead. The test block does that with DGM1.

**The caller of `TerrainBuilder` passes all water bodies** that reach the loaded area or 1 km around it, and every body beside those, each with its whole outline. If it cut the list or an outline to the loaded area, a lake's level could change with the area.

A water body may be cut off at the edge of a map extract. If both open ends lie at the edge of the box that the extract states, its outline is closed along that edge. If an end lies inside the box, the body is left out with a notice that names it; a shore is never guessed. The extract for the test place contains Lake Constance completely (checked on 2026-12-22: no way of its outline is missing, and every ring closes).

**Water bodies that overlap:** the map may hold a lake and a part of it as two bodies, as with Lake Constance and its part "Obersee". A body that lies wholly inside another one of standing water takes the level of the outer one, so that there is no step in the water.

**The sea** is mapped as coastlines, not as areas. Until slice C1 of [85-build-order.md](85-build-order.md) there is no sea; a scene with a coastline in it says so with a notice.

**Heights under buildings and at the ends of bridges** may be needed outside the loaded area. They come from the same source, spacing and corner heights as the terrain of the scene, so that walls and ground fit together, and they do not depend on the loaded area. A footprint without any ground is left out and counted in a notice.

### From the source's grid to the scene's grid

- **Spacing:** the larger of `SmallestDetailMetres` and the source's native spacing. Corners lie at whole multiples of it from the frame's origin.
- **Height of a corner:** its place is converted to the source's system and the height interpolated between the four surrounding cell centres. If one that carries weight has no data, the corner has none. Then the height is converted to up in the frame.
- **The same corner always gets the same bits,** whatever area is requested or loaded. So the builder reads as far beyond the loaded area as the steps above reach.
- **Conversion through fixed nodes:** converting every corner exactly costs far more than reading its height. So the exact conversion may be done only at nodes and interpolated between them. The nodes lie at whole multiples of a fixed distance from the frame's origin (start values: 64 m on the ground, 1,000 m in height), never at the edge of an area, so that the rule above holds. A corner may differ from the exact calculation by at most 0.5 mm in height where the ground is no steeper than 45 degrees. Where nodes do not keep to that, for example close to a pole, the exact calculation is used. A grid whose spacing is more than half the nodes' distance on the ground (32 m) converts every corner exactly, because the nodes would then cost more conversions than they save. So a height there can differ from the one of a finer grid by up to that tolerance.
- **Nodes are let go as soon as the rows between them are done.** Kept until the end of a build they grow with the area, not with the grid: 100 x 100 km took 3.0 million blocks and 1.2 GB (measured 2026-12-23), for 4 million corners.

## Ground from a surface model: `ground/2`

For places with only a surface model:

1. Mark cells that buildings or woodland touch, and their direct neighbours. An unmarked cell is open, unless water touches it: the surface model is flattened there. Such a cell keeps its height, but no estimate reads it.
2. For each marked cell take the open cells within 5 cells; widen the search until at least 8 are found, up to 20 cells (start values). Fit a plane to them (least squares), take the 20th percentile of their heights above or below it, and add the height of the plane at the marked cell. The result is never below the lowest of the cells found, never above the surface, and never more than 25 m below it (start value, see below). If the cells lie almost on one line, the plane has only the slope along that line and none across it: their spread across the line is then less than 5 percent of the spread along it, as variances counted in cells (start value). If fewer than 8 are found, the cell is a **far cell** and takes step 3. The notice counts the cells of each kind.
3. A far cell keeps the shape of the surface and loses only its cover: ground = surface - D. D comes from what the estimates of step 2 take off the surface at all estimated cells within 80 cells, about 2.4 km (start value). M is their weighted median, in steps of 1 cm.
   - The weight of an estimate at *r* cells is w = (1/r - 1/80)². It grows towards the estimate itself, so the nearest ones count most, and falls to zero at the reach, so no cell enters with a step.
   - A usual difference D0 = 2 m is mixed in with the constant weight w0 = 0.03: D = (W M + w0 D0) / (W + w0), where W is the sum of all w. D0 stays out of the median: inside it, the ground under an even wood would jump by the whole difference where w0 becomes the greater half. Along a straight edge it has half of the weight at 48 cells, about 1.5 km; close to estimates it hardly counts, and deep in a wood D runs smoothly into it. So every far cell has a value. **D0 is an assumption:** the middle of the differences at the test place, 1.52 m, in whole metres. The notice counts the cells where it has more than half of the weight.
   - The 25 m of step 2 also bound D, and so the ground from below, which the height extent needs: the lowest cell of the source within the search, less 25 m. The notice counts the near cells that were set to this limit.
4. Smooth the seam over 2 cells. This can lower a cell a little beyond the 25 m, because it takes in lower neighbours; the height extent allows for them. Never raise a cell above its original height, and never smooth across cells without data or cells that touch water.
5. Work on the source's own cells, with a margin of 24 cells around the area for the search and the smoothing, and one of 102 cells around far cells. Every cell reads the same cells in the same order, whatever area is asked for, so the result does not depend on it.

Published filters for laser scans work on dense points and expect bare ground between buildings; a 30 m grid does not show that. A trained correction was not considered for the first version: the known worldwide result of that kind excludes commercial use (note 41).

**Why a plane:** the plain percentile of cells around a place on a slope is a height from its downhill side, so the estimate is always too low there. At the test place it was worse than the untouched surface on slopes of 5 to 10 percent.

**Why a difference and not a height for far cells:** open ground kilometres away says nothing about the height of a hill under a wood, but the surface shows the hill, and the cover taken off nearby is a fair guess for the cover there. `ground/1` gave all far cells of a fixed tile of 64 x 64 cells one height, the 20th percentile of the tile's open cells. The ground then had steps at the edges of tiles, 15.5 m in the middle and up to 220.8 m, and at the edge towards the estimated cells, 5.4 m in the middle and up to 190.5 m (measured 2026-12-23). They showed as bright lines in a PPI picture. One difference for each tile was rejected as well: it leaves the edge towards the estimated cells.

**Why at most 25 m:** at the foot of a wooded hill the search finds only open cells below it and carries their plane under the hill. Without a limit 12,989 of 246,231 cells within 20 x 20 km around the test place lost more than 30 m, the worst 144 m, and the ground had steps of up to 112 m (measured 2026-12-23). Rejected after measuring, all still with D0 = 5 m:

- A shorter search of 12, 8 or 5 cells: the greatest step at far cells falls to 59 to 66 m only, and the error at the test place rises from 2.45 to 3.05 to 4.35 m, because dense towns need the long search.
- No estimate instead of a limited one: new edges, 9 to 13 m in the middle.
- A limit of 30 m: no smaller error, 2.45 against 2.46 m, but steps up to 5 m higher.
- The weighted mean in step 3: at the edge towards the near cells its middle step is 3.8 m, with the median 2.5 m, and it leaves the far cells 1.9 m too low on average, the median 0.2 m.

**Why the slope along a line:** beside a straight block of buildings the search often finds just two columns of open cells. That is the usual case, not a rare one. They show the slope along the block well. The slope across it would come from two neighbouring cells and be carried several cells further, so it is not used.

**Known limits:**

- On slopes above 10 percent the result can be worse than the untouched surface (3.56 against 2.66 m). There is no special case for that: the test place has too few such cells to choose a limit from.
- Beside a long straight block on a slope that rises across it, the estimate has no slope in that direction. Five cells from the open ground on a slope of 7 percent it is then about 7 m too low or too high, and never above the surface.
- In far cells the ground follows the roughness of the surface: gaps and stands of different age in a wood stay in the ground as bumps of a few metres.
- Deep in a large wood the cover is assumed (D0), not estimated.
- The limit of 25 m comes from one place. Under a thicker cover, such as old spruce stands or high buildings, the ground is too high by the rest.
- On steep wooded hills the ground can be about 25 m too low, and the greatest step between two near cells is 40 m where the surface has 32 m.
- A far cell that only borders on a wood loses the cover as well, though it carries none: the rim of a clearing with fewer than 8 open cells, or a bank between a wood and a canal. It is then too low.
- All of this applies only where no real ground model is given. The notice says so.
- The error is measured at one place only, with a constant difference of 0.56 m between the two height datums removed.

**Test of the error:** at the test place both a ground model and the worldwide surface model exist. The estimate is compared with the ground model after removing the constant difference between the two height datums. The measured error goes into the notice text, which says that it comes from one place and names the slopes.

**Measured on 2026-12-23** with the library itself, smoothing included (`GroundEstimateMeasurements`). Error against DGM1 in metres, as mean and root mean square (rms). "All" are the cells at buildings and woodland, 96 percent of the land cells there. "Near" are those with enough open cells within 20 cells. 208 cells at the edge of the ground model have no slope and are in no slope class.

| Cells | Number, all | Surface, mean / rms | `ground/2`, mean / rms | Number, near | Surface, mean / rms | `ground/2`, mean / rms |
|---|---|---|---|---|---|---|
| Together | 7,309 | +2.76 / 5.06 | -0.24 / 2.46 | 7,054 | +2.75 / 5.05 | -0.24 / 2.38 |
| Western half | 3,654 | +3.63 / 6.56 | -0.43 / 2.97 | 3,527 | +3.64 / 6.57 | -0.41 / 2.92 |
| Eastern half | 3,655 | +1.90 / 2.87 | -0.04 / 1.82 | 3,527 | +1.87 / 2.79 | -0.06 / 1.69 |
| Slope 0 to 2 % | 4,273 | +2.78 / 5.00 | -0.05 / 2.16 | 4,088 | +2.78 / 5.02 | -0.03 / 2.08 |
| Slope 2 to 5 % | 1,886 | +3.16 / 6.00 | -0.29 / 2.66 | 1,821 | +3.16 / 6.01 | -0.31 / 2.58 |
| Slope 5 to 10 % | 798 | +2.24 / 3.41 | -0.61 / 3.18 | 793 | +2.17 / 3.15 | -0.67 / 3.01 |
| Slope 10 to 20 % | 139 | +1.50 / 2.66 | -1.64 / 3.56 | 139 | +1.50 / 2.66 | -1.64 / 3.56 |
| Slope above 20 % | 5 | +1.83 / 2.55 | -3.17 / 3.73 | 5 | +1.83 / 2.55 | -3.17 / 3.73 |
| Far cells | 255 | +3.04 / 5.40 | -0.22 / 4.10 | | | |

`ground/1` had an rms of 2.48 m together and 4.64 m at far cells.

**Steps between neighbouring cells**, within 20 x 20 km around the test place (`PpiMeasurements`): 235,202 near cells, 11,029 far cells, none of them mostly with D0, and 18,442 near cells set to the limit of 25 m. In metres, as middle / 90 percent below / greatest:

| Between | Pairs | Surface | `ground/2` |
|---|---|---|---|
| Far cell and near cell | 1,637 | 1.8 / 6.1 / 22.8 | 2.6 / 7.9 / 29.4 |
| Two near cells | 443,153 | 1.3 / 5.8 / 32.1 | 0.5 / 3.1 / 40.2 |
| Two far cells | 21,148 | 2.0 / 6.5 / 27.0 | 2.0 / 6.5 / 27.0 |
