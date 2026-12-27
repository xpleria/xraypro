# The climb of roads

classification: [ATTN-PUBLIC]

- **Scope:** How does a vehicle on a sloping road get its climb rate, the same in SAR and in MTI?
- **Keywords:** climb rate, slope, road, bridge, tunnel, terrain, ground model, surface model, MTI, SAR, displacement, search area
- **Status:** forge: active
- **Updated:** 2026-12-27
- **Sources:** [moving vehicles in SAR images](57-sar-moving-vehicles.md); [weather, MTI and PPI](60-weather-mti-ppi.md); measurements with the real map and terrain of the test place, 2026-12-27, described on this page

**Approved on 2026-12-27 with three additions,** which are on this page: [the edge of the loaded terrain](#the-edge-of-the-loaded-terrain), [the choice before the terrain is known](#the-choice-before-the-terrain-is-known) and [jumps](#jumps). The slice comes before the tag `v0.2.0`.

## The fault

`World` has no terrain, so its ground vehicles have the climb rate 0. `Sar` and `Mti` put the vehicle on the terrain but keep that velocity. A radar that looks down sees a part of the climb, *climb · height of the radar / distance*, and this part is missing. In SAR the echo then lands beside its right place by *height of the radar · climb / V*.

## The rule

One function in `Core` gives the velocity of a target on a terrain. `Sar` calls it for every moment of the exposure, `Mti` for the time of the scan. Neither calculates a climb itself.

> climb = speed over ground · (height 15 m ahead − height 15 m behind) / 30 m

1. **Direction:** that of the horizontal velocity, not of the front. A vehicle that reverses uphill climbs.
2. **Heights are above sea level,** not above the plane of the terrain's frame. 100 km from the origin of a frame, level ground slopes by 1.6 percent against its plane.
3. **Limit:** at most 3 m/s up or down (start value). That is 8 percent at 36 m/s and 27 percent at 11 m/s. The search area of SAR needs a greatest value. At the test place 11 of 74,917 places away from bridges were above it.
4. **Only the vertical part changes.** Place, height, horizontal velocity and acceleration stay as they are.

### When the climb stays as the source gave it

| Case | Climb rate | Reason |
| --- | --- | --- |
| Target without `StandsOnGround` | The source's | It has its own height and its own velocity |
| `StandsOnGround`, and the source gives a climb rate other than 0 | The source's, without the limit | Whoever gives one knows the road better than the terrain does |
| `StandsOnGround`, and the climb rate is 0 | From the rule | 0 means "not given". A source cannot say "level road on sloping terrain" in this way; for that it gives its own heights |
| Standing vehicle | 0 | The speed over ground is 0. Waiting vehicles in SAR stay waiting |
| Ship | 0 | Water is level; differences in the terrain there are errors |
| On a bridge, in a tunnel, or within 20 m of one along the route | 0 | The terrain is not the road there, see below |
| No height at one of the two places (gap, end of the data) | 0 | As today. Half the distance would be a second rule for a few vehicles. The edge of what was loaded is no such case, [see below](#the-edge-of-the-loaded-terrain) |
| Terrain from a surface model, as it is or with estimated ground | 0, with a notice | It makes the result worse, see below |
| `Mti` without terrain | 0 | As today, with the notice `mti.no-terrain` |

### New in the public API

- `Core`: `GroundMotion.VelocityOn(TerrainResult, Target, TargetState)`. It is public because the modules share nothing but the public part of `Core`, and a source or product of an application can use it too. Beside it stand what a product needs before it has the terrain, and for the notice: `GreatestClimbMetresPerSecond` (3), `ReachMetres` (15), `ClimbsWithTerrain(Target, TargetState)` (whether the rule applies to a target) and `KnowsSlopes(TerrainResult)` (whether the terrain is a ground model).
- `Core`: `TargetState.RoadLeavesTerrain`, false by default. `World` sets it on bridges and up to 20 m before and behind them along the route, and in the same way at tunnels. The 20 m are the 15 m of the rule and some room. The route is that of one trip: at the start of a trip the bridge at the end of the trip before is not marked. The vehicle is still slow there. The road graph must keep the map's bridge mark for this, as it already does for tunnels. **Routes, places and times must not change.**
- Notices `sar.climb-unknown` and `mti.climb-unknown`: climb is left out because the ground heights come from a surface model. Only if at least one vehicle would have got one.

A ground model is recognised by `GroundGrid` together with an empty `TerrainOrigin.Method`.

## Why 30 m

Measured at the test place, 4.6 x 2.4 km, on all mapped roads for cars, every 2 m, away from bridges and with 25 m of the same road on both sides: 36,630 places. **Reference:** the slope at the middle of a parabola fitted to the 1 m ground model along the road, over 20 m to each side. It comes from the same terrain, so it shows the effect of the distance and not the error of the terrain, and it favours distances near its own length. The last column is the error of the echo along the path for a radar 3,000 m up at 100 m/s, with the usual speed of each kind of road.

| Distance, 1 m ground model | Error of the slope (rms) | Largest slope | Error of the echo (rms) |
| --- | --- | --- | --- |
| No climb, as today | 0.0152 | 0 | 5.2 m |
| 2 m | 0.0127 | 0.584 | 4.3 m |
| 10 m | 0.0072 | 0.303 | 2.6 m |
| 20 m | 0.0047 | 0.160 | 1.3 m |
| **30 m** | 0.0050 | 0.111 | **1.0 m** |
| 40 m | 0.0060 | 0.138 | 1.3 m |
| 60 m | 0.0075 | 0.118 | 1.7 m |
| 100 m | 0.0096 | 0.102 | 2.7 m |

- **Shorter:** kerbs, ditches and walls beside the road count as slope. **Longer:** tops and dips are flattened, and in bends both places lie beside the road.
- A line fitted through 21 heights over 30 m gives 0.9 m. That is not worth 21 heights instead of 2.
- **Coarser ground model:** with a grid of 90 m, the default of `Mti`, distances from 20 to 180 m all give 3.3 to 3.4 m. So 30 m holds for every grid.

## Why not from a surface model

The same 36,630 places, error of the echo (rms):

| Terrain | Distance | All | Slope below 1 % | 1 to 3 % | 3 to 5 % | Above 5 % |
| --- | --- | --- | --- | --- | --- | --- |
| No climb, as today | none | 5.2 m | 1.7 m | 6.4 m | 13.4 m | 19.4 m |
| Ground model, 1 m | 30 m | 1.0 m | 0.9 m | 1.2 m | 1.4 m | 3.0 m |
| Ground model, 90 m | 90 m | 3.3 m | 1.8 m | 4.0 m | 7.1 m | 11.8 m |
| Surface model, 90 m, as it is | 180 m | 4.8 m | 4.1 m | 5.0 m | 7.6 m | 11.8 m |
| Ground estimated from it, 30 m | 30 m | 9.9 m | 8.6 m | 11.0 m | 16.1 m | 15.2 m |
| Ground estimated from it, 30 m | 180 m | 5.2 m | 3.9 m | 6.3 m | 9.7 m | 12.8 m |

Houses and trees look like slopes. With 30 m the estimated ground makes the image worse than no climb on all but the steepest roads. With 180 m the mean gains little or nothing, and level roads, 70 percent of the places, get two to three times the error.

**What this costs:** in mountains without a ground model, a climb over 180 m would probably be better than none; above 5 percent it was here too. The test place has only 540 such places, too few for a rule of its own. It stays a named limit.

## Bridges and tunnels

Below a deck the terrain falls to the road or river underneath. The test place has 11 bridges with 373 places. Taken as truth: a straight line between the ground 10 m before and 10 m behind the deck.

| Climb on the bridge | Error of the slope (rms) |
| --- | --- |
| **0** | 0.023 |
| Terrain, over 30 m | 0.120 |
| Terrain, over 100 m | 0.035 |
| Terrain, over 180 m | 0.022 |

So 0 is five times better than the rule. The 180 m are no better than 0 and worse everywhere else. Near a bridge the 30 m still reach under the deck, hence the 20 m. A vehicle still stands on the terrain below the bridge, as today.

`World` leaves out vehicles in tunnels. The mark matters there for the 20 m outside, where the terrain rises over the portal.

## The edge of the loaded terrain

The rule reads heights 15 m ahead of the vehicle and 15 m behind it. If one of them lay outside the loaded terrain, the climb would be 0. A vehicle near that edge would then have a climb in one image and none in its neighbour, and its echo would jump by some 20 m between them. **So the terrain reaches at least 15 m farther than every place where a vehicle is drawn.** Climb 0 is left for real gaps and for the end of the data.

- **`Sar`, scene of the image:** the box around the places of a vehicle becomes 15 m larger on every side. A vehicle counts as inside only if the loaded area holds that box and what can hide it. All others get a small scene. The scene of the image itself does not grow.
- **`Sar`, small scenes:** they are loaded for the same box, so they reach far enough by themselves.
- **`Sar`, if the source has no vehicles for the wider area:** until now all vehicles of the scene were drawn in it, also those at its edge. Now those at the edge get a small scene here too. The notice `sar.outside-vehicles-missing` stays.
- **`Mti`:** the loaded area becomes 15 m larger on every side, for ground targets only. Until now a sector with one side towards north ended exactly below the vehicles on that side.

## The choice before the terrain is known

`MovingVehicles.Expect` decides whether the echo of a vehicle from outside can touch the image at all, before its ground is known. For a vehicle to which the rule applies it now allows **every climb from −3 to 3 m/s.** Otherwise it would drop vehicles that the wider search area has just found.

The place along the path changes evenly with the climb, so the two ends hold everything between them. The distance does not: it is greatest where the echo is not displaced, and that can lie between the ends. That climb is tried as well.

**Every height of the ground between the lowest and the highest is held too.** Without a climb the distance grows steadily with the depth below the radar. With one it is smallest at some depth *-(c/V) · s / (1 - (c/V)²)*, where *s* is how far ahead the echo would seem to be at the radar's own height. That matters only for ground a few hundred metres below the radar, and by a few metres. Whether the echo is displaced too far for this aircraft is asked for the least and the greatest climb on the lowest and the highest ground. The vehicle gets 1 m of room on every side for what its corners do not hold exactly. Whether the terrain gives a climb at all is taken from the main scene. A scene source of the user's own that answers with a surface model for the image and with a ground model for a small scene, both with the same origin, can therefore lose a vehicle from outside; the library's own source does not do that.

**Two rare gaps stay in that choice,** found by a review of the calculation and not seen in an image:

- It takes the point of the path abeam of the vehicle for the lowest ground. On higher ground the vehicle stands farther along the path by its distance along the path x the height above the lowest ground / the Earth's radius: 6 m for 12.7 km and 3,000 m. The expected echo is then off by that x the vehicle's speed along the path / the aircraft's speed: below 1 m for 14 m/s and 100 m/s, about 2 m for 36 m/s and 100 m/s, but 6 m or more if the vehicle is as fast as the aircraft. The choice has 1 m and one pixel of room.
- With the radar only some metres above a vehicle, the greatest distance of an echo can lie between the corners of the box that is calculated.

**On a surface model no climb is allowed for,** because none can come: otherwise vehicles that never appear could take the 50 places for vehicles from outside. The small scenes stand on the same terrain as the image, so the image's terrain decides.

## What changes in SAR

- **The echo** of a vehicle on a slope moves along the path, by 21 m in the example below. Its shadow and its true place stay.
- **Smear:** the slope changes while the vehicle drives. Over 28 m of road (2 s at 14 m/s) it changes by 0.005 at half of the places and by more than 0.022 at one in ten: 2 m and 9 m of echo.
- **The search area** gets the climb *c* = 3 m/s. In step 3 of [page 57](57-sar-moving-vehicles.md#search-area), *D(y)* becomes the smaller of *k · √(y² + L²) + e* and *½ · √(y² + H²)*, with *e = H · c / V*. The far edge then has *a = p · (L + e)* and

  *r = (a + √(a² + (1 − p²) · (Y² + b² + 2·L·e + e²))) / (1 − p²)*,

  with *e* = 0 for the second case (*p* = ½). The near edge keeps its formula with the new *D*.

| Aircraft, exposure, *H* = 3,000 m, edges at 9 and 10 km | Before the near edge | Behind the far edge | Along the path, each side |
| --- | --- | --- | --- |
| 100 m/s, 2 s | 1 m, as today | 814 m (today 775 m) | 3,984 m (3,879 m) |
| 20 m/s, 2 s | 0 m, as today | 1,715 m, as today | 6,046 m, as today |
| 100 m/s, 32 s | 267 m, as today | 1,768 m (1,706 m) | 4,398 m (4,286 m) |

The new formula was compared with single vehicles at 36 m/s: headings in steps of 2 degrees, five climb rates from −3 to 3 m/s, three moments, distances in steps of 5 m. For the first and last row they needed at most 795 and 1,535 m behind the far edge, 0 and 220 m before the near edge, and 3,976 and 4,282 m along the path. All are within the formula.

A vehicle whose own source gives more than 3 m/s can be missed at the edge of the search, like one faster than 36 m/s.

### Jumps

Where the climb changes to 0, the echo jumps, by about 21 m in the example below. That happens 20 m before and behind a bridge or tunnel, and at a gap in the terrain. The guide names it beside the jump at bends, together with the limit for surface models: outside the area of a ground model the fault on slopes stays.

## What changes in MTI

- **The speed along the line of sight** of ground targets, by *climb · height of the radar / distance*. For 14 m/s on 5 percent: 0.20 m/s from 3,000 m up at 10.4 km, 0.23 m/s from 10,000 m at 30 km, 0.07 m/s at 100 km.
- **A plot can appear or vanish** if its target is close to the smallest speed that the radar detects. Random draws depend on the identity of the target, so no other plot changes.
- **Tracks** of ground targets give a climb rate (`Track.ClimbMetresPerSecond`), until now always 0. Speed over ground and course stay.
- **Air and ship targets** do not change.
- **SAR and MTI agree exactly on the same terrain.** With their usual grids, 1 m and 90 m, the same vehicle can get two different slopes; the first table and the text below it give the size.
- **The demo and the real-data check:** `Mti` takes the first source that covers its whole sector. The ground model covers only the test place, so the expected answer comes from the surface model: the same ground plots and tracks as before, with the new notice. If numbers change there, something is wrong. The SAR images of the check use the ground model, so their moving vehicles may move; both systems must still agree.

## Known answers and tests

Radar 3,000 m above the vehicle, 10,000 m away on the ground, *V* = 100 m/s, vehicle at 14 m/s, terrain an even slope of 5 percent that rises away from the radar. Climb 0.70 m/s.

| Vehicle | Along the line of sight | Displacement along the path | Today |
| --- | --- | --- | --- |
| Uphill, away from the radar | 13.21 m/s away | −1,379.0 m | 13.41 m/s, −1,400.0 m |
| Downhill, towards the radar | 13.21 m/s nearer | +1,379.0 m | 13.41 m/s, +1,400.0 m |
| Across the slope | 0 | 0 | the same |

1. **The table,** in `Sar` as the place of the echo in the image and in `Mti` as the speed of the plot. The first two rows must fail on today's code.
2. **The same terrain and vehicle in both modules:** the displacement in SAR and the speed in MTI fit together, *s = −R · R′ / V*.
3. **Level ground 100 km from the origin of the frame:** climb 0. Fails if heights are taken from the plane.
4. **Every row of the table of cases** has a test: own climb rate, reversing, standing, ship, mark, edge, gap, both kinds of surface model with the notice, limit.
5. **`World`:** the mark on a bridge, 19 m before it and not 21 m before it, along a route with a bend; the same at a tunnel. Routes, places and times are the same as before for a fixed seed.
6. **Search area:** the test that tries vehicles one by one also tries climb rates of −3 and 3 m/s, at both edges and along the path.
7. **The same vehicle in two images:** on a slope close to the edge of the loaded area, in two neighbouring images and as a vehicle from outside, with the same place of the echo each time.
8. **A vehicle that appears only because of its climb,** from outside the scene.
9. **Real data, once, not in the repository:** one image and one MTI scan before and after. Vehicles on level roads stay within a pixel, the others move by the calculated distance. The time of the usual 2 s image is measured again.

### Result with real data

Measured on 2026-12-27 at the test place, before and with this slice. The roads there are flat: the climbs lie between -0.30 and 0.25 m/s.

- **Image,** 1 x 1 km at 1 m, 2 s, radar 3,000 m up at 100 m/s and 10 km away, ground model of 1 m, without grain. The same 20 vehicles have an echo in both. 16 have no climb, and their echoes did not move. The other four moved by 0.0 to 2.6 m, and each is within 0.2 m of the calculated distance.
- **Usual MTI scan,** 20 km all around: the surface model is used. All 1,840 plots and 6,980 tracks are the same as before.
- **MTI scan on the ground model,** 1.35 km all around from 1,000 m up: 165 plots and tracks. Of the tracks only the climb changed, for 31 of them. The speed of the plots changed by up to 0.17 m/s, as calculated from the climb.
- **Time of the usual 2 s image with vehicles:** 3.15 s before, 3.17 s now, averages of 20 images each beside other light work. No difference can be seen.

## Rejected alternatives

| Alternative | Reason |
| --- | --- |
| `World` gives the climb rate | It has no terrain. It would need one for every request, and its heights could differ from those of the product |
| Each module calculates it | The two would drift apart |
| Slope of the grid cell under the vehicle | With 1 m cells this is the row for 2 m |
| Distance that depends on the grid | No gain on a ground model |
| Load 15 m more around the scene of the image | Every image would load more for a few vehicles at its edge, which have the small scenes already |
| Follow the bent road instead of a straight line | The source gives no road, and 30 m are short enough: 2.2 m beside the road in a bend of 50 m radius |
| Recognise bridges by a steep slope | More than half of the places on bridges are below 10 percent |
| Give the climb of the deck from its two ends | Better than 0, but the source would have to give both ends, for a few metres of echo |

## Not in this slice

`Sar` and `Mti` each have their own function for the height at a place. The new function reads its heights itself and does not replace them, because that could change the last digits of existing results. A test in each of the two modules compares its heights with those of the climb. `Sar` divides a cell of the terrain into two triangles, while `Mti` and the climb take one bent surface through its four corners. Within a bent cell the heights therefore differ, by at most a quarter of its twist; the climb is still the same in both products.

## Order of work

1. `Core`: the function and the mark. 2. `World`: the mark. 3. `Sar`: velocity, search area, notice. 4. `Mti`: velocity, notice. 5. Guide, change list, known limits and page 57. One commit each, with its tests. The slice is merged as a whole, so that no version on `main` has the climb in one module only.
