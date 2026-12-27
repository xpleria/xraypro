# Moving vehicles in SAR images

classification: [ATTN-PUBLIC]

- **Scope:** Where and how does a moving vehicle appear in a SAR image, and what must the first image already prepare for it?
- **Keywords:** moving vehicles, displacement, smear, exposure, path speed, radial speed, shadow, acceleration, margins, parked cars, ITargetSource
- **Status:** forge: active
- **Updated:** 2026-12-28
- **Sources:** [requirements, "SAR images"](../../../../docs/02-requirements.md); [plan, step 5](../20-radar-products-plan.md); Weihing et al. 2006 and two texts on shadows, linked in place, read 2026-12-22 (the first in long extracts, the other two in the parts quoted by the search service); arithmetic on this page

**Decided:** the first images show parked cars only. Moving vehicles follow in step 5 of the plan and are required before the project counts as finished. They are the same vehicles as in MTI. How this is done was approved with this page on 2026-12-22. On 2026-12-23 it was compared with the finished image code and changed: exposure, waiting vehicles, memory, rays, and what V1 has to add. The second part (V2) was approved the same day: vehicles from outside the scene, then the shadow; [note 64](../64-radar-products-moving-vehicles-v2.md) has the calculations behind it.

## What a real SAR shows

A SAR image is collected over some seconds. The processing assumes that everything stands still, and finds the position along the flight path from the way the range changes. A moving vehicle changes the range as well, so it is put in the wrong place.

[Weihing et al. 2006](https://www.isprs.org/proceedings/xxxvi/part7/pdf/002.pdf) give the effects, with *R* the slant range, *V* the speed of the radar and *T* the exposure time:

| Motion of the vehicle | Effect in the image | Size |
| --- | --- | --- |
| Along the line of sight, speed *v_los*, positive when the range grows | Displaced along the flight path | −R · v_los / V |
| Along the flight path, speed *v_x* | Smeared along the flight path | about 2 · v_x · T |
| Acceleration along the line of sight | Smeared along the flight path | grows with R · T / V |

The sign means: **a receding vehicle appears shifted against the direction of flight, an approaching one shifted with it.**

## The rule

The library does not add up these formulas one by one. It uses the statement behind them:

> At each moment, the echo lands where a standing point with the same range and the same range rate would lie.

For a moment *t*, let *R* be the distance from the radar to the point on the vehicle and *R′* its rate of change, both with the real motion of radar and vehicle. The radar moves along the virtual path and is **exactly abeam of the vehicle in the middle of the exposure**. Then, measured from the radar's position at that moment:

> along the path: s = −R · R′ / V
> closest range: R_c = √(R² − s²)

Applied to moments across the exposure, this gives the displacement, the smear, the effect of acceleration and the small shift in range together. A standing vehicle lands exactly in its true place.

**Checked in two ways.** The rule gives the published formulas for small speeds. In addition, the echo of a moving point was focused numerically with the filter for standing points, as a real processor does (wavelength 0.031 m, 2 s): the peak lies at −1,000.0 m for the receding vehicle below, and the smear of the third case measures 36 m at half height against 38 m from the rule.

### Known answers

Radar 3,000 m high, 10,000 m away on the ground, *V* = 100 m/s, *T* = 2 s. **All speeds are horizontal speeds over the ground.** 10 m/s away from the radar on the ground is 9.58 m/s along the line of sight; 10 m/s along the line of sight itself would displace the echo by 1,044.03 m.

| Vehicle, speed over ground | Displacement along the path | Shift in ground range | Smear along the path | Smear across, on the ground |
| --- | --- | --- | --- | --- |
| Standing | 0 | 0 | 0 | 0 |
| Receding at 10 m/s | −1,000.00 m | −50.13 m | 2.00 m | 0.20 m |
| Approaching at 10 m/s | +1,000.00 m | −50.13 m | 2.00 m | 0.20 m |
| With the flight at 10 m/s | 0 | 0 | 38.00 m | 0.08 m |
| Against the flight at 10 m/s | 0 | 0 | 42.00 m | 0.13 m |
| Receding at 10 m/s, braking with 1 m/s² | −1,000.00 m | −50.13 m | 198 m | 19.9 m |

- Displacement and shift hold for the middle of the exposure.
- **Smear is the extent of the places** that one point of the vehicle takes during the exposure, the greatest minus the smallest. A test measures it with speckle and resolution filter off, for a vehicle one pixel in size, and allows one pixel at each end. The width at half height, as in the numerical check, is a little smaller.
- The last line shows that braking and turning vehicles nearly dissolve, in both directions. That is realistic and no fault.

## The exposure

The centre time and the path speed are already part of `SarGeometry`. Only the duration is new: `SarRequest.ExposureSeconds` sets it, and `SarImageHeader.ExposureSeconds` states the one used. `SarImage.ExposureSeconds` states it too, for callers who take the finished image and never see the header. Both are null if the image cannot have moving vehicles: without an `ITargetSource`, or if the path speed is unknown or below 20 m/s. There is no type `SarExposure`; it would hold the other two values a second time.

- **Centre time** is the time of the `SarArea`, and so of the aircraft's position. A request has no other time.
- **Path speed** is the aircraft's real speed over ground at that time, applied along the virtual path of [50-sar-pipeline.md](50-sar-pipeline.md). The direction along that path is the one closer to the real course; if both are equally close, the radar looks to the right.
  Using only the part of the speed that lies along the virtual path was rejected: an aircraft flying towards the area would get nearly zero and unlimited displacements.
- **Duration** follows from the resolution *ρ* along the path: *T = λ · R / (2 · V · ρ)*, from the azimuth frequency rate in the paper above. The wavelength *λ* is an option (start value 0.031 m). With the values above and *ρ* = 0.75 m this gives 2.16 s. *ρ* is the resolution used for the image, but at least one pixel: a request may ask for the resolution 0, which would give an endless exposure.
- In a series of images all share centre time and path speed. The duration uses the distance of the series' anchor, so with equal resolution an echo at a shared edge appears the same in both (see [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md)).
- An application can set the duration itself with `ExposureSeconds`. It must be finite and above 0, otherwise the request is refused.
- If the path speed is unknown or below 20 m/s (start value), no moving vehicles are drawn, with a notice.

### Moments, and the longest exposure

The exposure is divided into *n* equal steps between *n* + 1 moments:

- **A step lasts at most 0.5 s, and there are at least 16 and at most 64 steps** (start values): *n* = *T* / 0.5 s, rounded up to an even number, within these bounds. Up to 8 s it stays at 16 steps and 17 moments.
- **Why even:** only then is one of the moments the centre time. The region of the aircraft is checked there, as in MTI, and a vehicle's place and displacement belong to it. With 31 steps the nearest moment lies 0.25 s beside it, which is 9 m at 36 m/s: a vehicle at the edge of the region could be in MTI and missing in the image.
- **Above 32 s, 32 s are used for the vehicles,** around the same centre time, with the notice `sar.exposure-shortened` if a moving vehicle is drawn. The header states the 32 s. This holds for a calculated duration and for one that was set.

| Radar, distance, resolution | *T* | Steps |
| --- | --- | --- |
| 100 m/s, 10.4 km, 0.75 m | 2.2 s | 16 |
| 200 m/s, 100 km, 0.5 m | 15.5 s | 32 |
| 200 m/s, 200 km, 0.5 m | 31 s | 62 |
| 20 m/s, 100 km, 0.5 m | 155 s, shortened to 32 s | 64 |

**Why not always 17 moments:** at 155 s they lie nearly 10 s apart, and a vehicle passes a whole corner between two of them. With 0.5 s, a car that turns with 2.5 m/s² is at most 0.08 m beside the straight line between two moments.

**What shortening changes:** the vehicle's place and its displacement stay right, because they belong to the centre time. Its smear is too short and therefore too bright; in the last row only about a fifth of the exposure counts.

The exposure affects moving vehicles only. The static scene keeps the simple line-by-line geometry.

## Where the vehicles come from

`Sar` takes an optional `ITargetSource` from `Core`, the same interface that `Mti` uses. The module rule holds: `Sar` does not know `World`.

- `Sar` asks for ground vehicles with their states at all moments of the exposure. Position, velocity and acceleration come from the same function of seed, place and time as in MTI. So both products agree by construction, not by copying.
- The region of the aircraft limits the vehicles, as in MTI.
- A vehicle that stands on the ground (`Target.StandsOnGround`) takes its height from the terrain of the scene, in the same way as in MTI ([60-weather-mti-ppi.md](60-weather-mti-ppi.md)).
- The notice `sar.moving-not-drawn` says that something asked for is missing: `ExposureSeconds` is set but there is no `ITargetSource`, or there is one but the path speed is unknown or below 20 m/s. **Without a source and without `ExposureSeconds` there is no notice** (changed 2026-12-23): whoever gives no source has decided so. A notice on every image would teach people not to read them, and an application written for `0.1.0` would get a new one without having changed anything.
- Vessels are an option for later: the rule is the same, but their rolling adds effects that it does not cover.

**A waiting vehicle** has speed zero and the same place at **all** moments. It belongs to the static scene everywhere, like a parked car: the same shape as `PropKind.Car`, the same surface, the ground of the scene below it.

- It counts for the margins, for `LineTops`, for the estimate of the rays and for the memory of the scene. Before the scene is loaded its top is not known; the highest ground plus 10 m is used (start value). If a waiting vehicle reaches higher, the area is chosen again with its height. That may be too high but never too low.
- So "a standing vehicle gives the same pixels as a prop" holds by construction, and it has its normal shadow and double reflections already in V1.
- It is not one of the 1,000 vehicles below and is never left out.
- It must not also appear as a parked prop; [40-simulation.md](40-simulation.md) keeps the two apart.

A vehicle that stops or starts during the exposure is a moving one.

## Drawing

1. **Find candidates** in the search area below. Keep those whose echo or shadow touches the image.
2. **Trace each vehicle with rays of its own,** once per time step, at its place in the middle of the step and with the weight 1/*n*. The static scene hides it.
3. **Its echo goes where the rule puts it,** spread evenly between the places at the start and end of the time step, so no gaps appear.
4. **The static scene is traced once,** as without vehicles. Where a vehicle stands in front of it for a part of the exposure, its echo is weakened by that part (see "The shadow").

**A moving vehicle has no double reflections** (decided 2026-12-23). Measured on a parked car and a parked lorry, they make the echo at most 1.4 times as bright, and only within about 10 degrees of four directions: along the path and across it. A car that waits and then drives off can lose that much.

The vehicles form a small geometry of their own per time step. The nearer hit of both geometries counts; at equal distance the static scene wins. **The ray-tracing interface needs no change**, also not for a graphics card.

**With a graphics card** (decided on 2026-12-28, built with slice C2):

- **Every scene of vehicles is prepared by the processor version,** whichever tracer the application gives: the scene of each time step, and the small scene around a vehicle from outside. Until now the given tracer prepares them.
- Their rays against the **static** scene go to the given tracer, like all others: large batches to the card, small ones to the processor.
- So an image needs memory of the card once, for the static scene. It cannot hold that and wait for more, and images cannot block each other.
- The limits for vehicles stay right, because they are calculated for the processor version.
- Which vehicles are drawn does not depend on the tracer.

### Memory, rays and heights

A picture without moving vehicles must stay the same, bit for bit, and **which vehicles are drawn must not depend on the number of threads.**

- **Each vehicle adds up its echoes by itself first:** for every image row that they touch, one run of columns. Only the sums go to the rows. One entry per echo, as for double reflections, would be too much: about 2.7 MB for one braking car with 198 m of smear.
- **The size of these runs is calculated before any ray,** as an upper bound from the vehicle's states and size.
- **The vehicles' share comes first.** It is at most half (start value) of what `MaxMemoryBytes` leaves after the scene and one block at a time. That number does not contain the threads. The threads get what the vehicles do not need, so vehicles can cost speed, but an image is never refused because of their memory.
- **If the share is not enough,** the vehicles are taken in the order of their `Id`; one that no longer fits is left out, and the next one is tried. The same request with the same settings always leaves out the same ones. The notice `sar.vehicles-left-out` gives their number. The limit of 1,000 vehicles uses the same order and the same notice.
- An image returned in memory leaves less than one handed over row by row. Close to the limit the two can therefore differ in their vehicles, never without the notice.
- **In a series, each image chooses for itself,** by its own memory and its own limit of 1,000. Close to either limit a vehicle can therefore be in one image and missing in its neighbour; every image that leaves one out has the notice. Choosing once for the whole series is not possible, because an image does not know which others will follow.
- **Rays:** once the vehicles are known, theirs are added to the estimate from which the limit follows. The usual limit counts a ray of the static scene once for each height layer; a ray to a vehicle has no layers. `SarImager.Estimate` loads no data and does not contain them.
- **Heights:** `LineTops` and the margins of the static scene do not know moving vehicles. Their rays get tops and margins of their own, which include the vehicle. Otherwise a tall lorry would be cut off at the edge of a height layer, or would change the picture around it.

### The shadow

The shadow is missing ground echo, not an echo, so **it stays at the vehicle's true place** ([Remote Sensing 13, 3012](https://www.mdpi.com/2072-4292/13/15/3012)). It is also weaker: the vehicle covers each spot only for a part of the exposure, so the ground is merely somewhat darker there ([AFIT thesis on shadows in SAR](https://scholar.afit.edu/cgi/viewcontent.cgi?article=3529&context=etd)).

**How it is calculated** (approved and built 2026-12-23, in `VehicleShadows`): a vehicle never changes *what* the radar sees of the static scene, only *whether* it sees it. So the static scene is traced once, and each echo is multiplied by the share of the time steps in which no vehicle stands in front. A vehicle is a box, so this needs no rays. Two vehicles that hide the same spot in the same step count once.

**A vehicle darkens only what lies behind it as seen from the radar,** on the ground and on walls. That it can also block the way back of a double reflection is left out. The first leg is weakened, because it belongs to the same place.

- **In `LineTracer`:** each lit interval between two rays is multiplied by the mean of the shares seen at its two ends. An edge of a shadow is therefore right to half the distance between two rays. Without moving vehicles this step does not exist, and the image is the same bit for bit.
- **The shadow does not need the echo.** A vehicle whose echo lies outside the image, or that is too fast for the aircraft, still throws its shadow.
- **A vehicle beside the image, on the side of the radar,** throws its shadow into it if the shadow is long enough. The loaded scene reaches as far towards the radar as anything can hide the image, vehicles included. So a vehicle that stands outside the loaded scene cannot reach the image with its shadow, and needs none. **This holds for vehicles up to 10 m high** (`WaitingVehicles.RoomMetres`): the area is chosen before the vehicles are known. A taller one from an application's own source, just outside the loaded scene, is not known then, and its shadow can be missing.
- **Limits:** at most 1,000 vehicles with a shadow, in the order of their `Id`, and the memory that their echoes leave of the vehicles' share. The notice `sar.shadows-left-out` gives the number of the others.

Example: a car 4.5 m long at 10 m/s covers 20 m in 2 s, so a spot on its track is hidden for 0.45 s and loses about 23 percent of its brightness. With 16 steps a single spot is hidden in three or four of them, so it loses 19 or 25 percent; the mean is right.

So a road in the image can show a faint dark trace on the road and the bright echo hundreds of metres away, perhaps on a roof. The guide explains this, because it looks like an error.

### Search area

The margins of page 50 do not cover displaced vehicles. The search area for vehicles is larger, **in every direction**. With *v_max* the greatest speed over ground, *k = v_max / V* and *Y* the distance of the area's far edge on the ground:

- **Beyond the far edge:** in the middle of the exposure an echo appears nearer to the radar than its vehicle, or as far away. A vehicle 10 km away at 36 m/s moves 670 m towards it. So vehicles behind the far edge can appear inside.
- **Towards the radar:** before and after the middle, an echo can also appear farther away than its vehicle. So vehicles in front of the near edge can appear inside as well.
- **Along the path,** to each side: the greatest displacement at the far end of the search, plus the smear *2 · v_max · T*.
- **Limit for slow aircraft:** a displacement of more than half the vehicle's distance from the path lies far outside any real beam (start value). This is judged at every moment of the exposure. A step that begins or ends with such a moment is not drawn, and a vehicle that loses a step counts in the notice, because its echo is too faint.

**The formula** (changed 2026-12-27; before, it held only for the middle of the exposure). All distances are on level ground, *y* is the vehicle's distance from the path at the moment of the echo, and *H* the radar's height above the ground.

1. At a moment the vehicle is *x* ahead of the radar. Its echo lies *x + d* ahead, where *d* is the displacement, and keeps the distance from the radar. So it appears at the distance *Y* from the path with *Y² = y² + x² − (x + d)²*.
2. The radar and the vehicle are abeam in the middle of the exposure, so *|x|* is at most *L = (V + v_max) · T / 2*.
3. The displacement is the vehicle's speed along the line of sight times the distance, divided by *V*. So *|d|* is at most *D(y)*, the smaller of *k · √(y² + L²) + e* and, by the limit for slow aircraft, *½ · √(y² + H²)*. Here *e = H · c / V* is the part of a climb of *c* = 3 m/s ([page 58](58-climb-of-roads.md#what-changes-in-sar)).
4. **Far edge:** from 1, *y² = Y² + 2xd + d²*, which is at most *Y² + 2 · L · D(y) + D(y)²*. The search ends at the greatest *y* that fulfils this. With *D(y) = p · √(y² + b²) + e*, *r = √(y² + b²)* and *a = p · (L + e)* it is a quadratic equation:
   *r = (a + √(a² + (1 − p²) · (Y² + b² + 2·L·e + e²))) / (1 − p²)*, and *y = √(r² − b²)*.
   It is solved for *p = k, b = L* and for *p = ½, b = H, e = 0*, and **the smaller result counts**. From *k* = 1 on, for example at the permitted 20 m/s, where *k* is 1.8, only the second one has a solution.
5. **Near edge,** at the distance *N*: from 1, *y² = N² − x² + (x + d)²*, which is at least *N² − L² + max(0, L − D(N))²*. The search begins at the root of that.
6. **Along the path:** the echo lies *d* beside its vehicle, so *D(y)* at the far end of the search is enough. The smear is added because the source is asked for whole tracks.
7. **Size of the vehicle:** steps 1 to 6 hold for its middle, but a lorry can reach into the image with its front only. So 10 m are added on every side (start value, `MovingVehicles.GreatestHalfDiagonal`); a lorry of 16.5 m needs 8.4 m. The figures below are without them.

For a height *H* = 3,000 m, a vehicle at 36 m/s, a near edge at 9 km and a far edge at 10 km, without the smear:

| Aircraft, exposure | Before the near edge | Behind the far edge | Along the path, each side |
| --- | --- | --- | --- |
| 100 m/s, 2 s | 1 m | 814 m | 3,984 m |
| 20 m/s, 2 s | 0 m | 1,715 m | 6,046 m |
| 100 m/s, 32 s | 267 m | 1,768 m | 4,398 m |

**The area is wider than needed, on purpose.** Steps 2 and 3 take the greatest *x* and the greatest *d* together, but a vehicle has them in different directions: driving along the path makes *x* long, driving across it makes *d* long. So the worst real vehicle needs less, above all with long exposures. This table is without a climb; [page 58](58-climb-of-roads.md#what-changes-in-sar) has the figures with one:

| Edge, aircraft at 100 m/s | Needed | Formula | Before the change |
| --- | --- | --- | --- |
| Far edge at 10 km, 2 s | about 760 m | 775 m | 719 m |
| Far edge at 10 km, 32 s | about 1,480 m | 1,706 m | 719 m |
| Near edge at 3 km, 32 s | about 380 m | 770 m | 0 m |

**How "needed" was found:** a vehicle at 36 m/s, abeam of the radar in the middle of the exposure. All headings in steps of 1 degree, at the start, the middle and the end of the exposure, with the place that this heading gives at that time, and distances from the path in steps of 5 m. For each, step 1 gives the place of the echo; displacements above the limit for slow aircraft do not count. The farthest and the nearest distance whose echo lies between the two edges are the values in the table, exact to 5 m. For the first two rows the edges are 9 and 10 km away, for the last one 3 and 4 km.

An area that is somewhat too wide costs a few vehicles more; one that is too narrow loses an echo. A test tries places, headings, speeds and climbs one by one without this formula, at both edges and along the path.

**Where the margin reaches the point below the radar** (the value under the root in step 5 is 0 or less), the search begins there and not beyond it, unless the loaded area itself reaches farther. The radar looks to one side only: a vehicle on the other side has the same distance, but no ray goes there and it has no echo. If a vehicle crosses the path, only the steps on the radar's side count. That is no missing echo, so there is no notice.

**A limit of the notice:** a vehicle that loses steps counts in every image that shows a part of its echo. If only the lost part would lie in an image, the vehicle can stand outside the search area. That image then has no notice. It shows no wrong echo, and neither does a larger one: that part is drawn nowhere.

Only vehicles are queried there, not buildings. At the start density of 0.05 per square kilometre, a 1 km image centred at 10 km has less than one vehicle in its search area of 17 km²; at a hundred times that density about 85.

- A kept vehicle outside the loaded scene may still be hidden by a building; the next section says how that is found out.
- At most 1,000 moving vehicles are drawn per image (start value); above that the request continues without the rest, with a notice.
- A vehicle inside the area whose echo falls outside leaves only its shadow.
- **If the source has no data for this area, takes too long or finds it too large,** the image has only the vehicles of its own scene, with the notice `sar.outside-vehicles-missing`. Without this rule an image could fail because of roads kilometres away.

### Vehicles from outside the scene

Built in `OutsideVehicles`. In the example of this page with vehicles at 14 m/s, 71 percent of the echoes in the image come from vehicles that the loaded scene does not contain.

1. **Which ones:** all whose places during the exposure, or anything in front that can hide them, reach beyond the loaded scene. The places include 15 m of ground on every side, from which the climb is taken ([page 58](58-climb-of-roads.md#the-edge-of-the-loaded-terrain)). So a vehicle in the margin of the scene counts as one from outside if the wall that hides it could be missing.
2. **Choose before loading.** First the echo is calculated for every height that ground can have (-500 to 9,000 m); that needs no data and drops nearly all others. Then the source is asked for the heights at the vehicle, and the echo is calculated for the lowest and the highest ground there. Both steps keep too many rather than too few.
3. **Load one small scene for each,** around its places during the exposure, reaching towards the radar as far as something can hide it. The area is found like that of the image: from the widest one inwards. It must stand on the terrain of the image.
4. **Decide with the real ground** whether the echo touches the image. Then trace the vehicle against its small scene, keep its sums and let the scene go.

- **At most 50 small scenes per image** (start value), in the order of `Id`. The rest is counted in `sar.vehicles-left-out`, whose text names the 50. They count among the 1,000 as well, after those inside the scene.
- **No data at that place:** the vehicle is left out and counted; the image does not fail.
- **Memory:** two small scenes at once (start value), whatever the number of threads. They may take as much as the vehicles' echoes, because the threads have nothing yet. A scene that does not fit leaves its vehicle out.
- **Which vehicles hide one from outside:** waiting ones do, because they are put into the small scene. **Moving ones do not:** each vehicle is traced alone. Vehicles inside the loaded scene do hide each other.
- **Credits, notices and seeds** of the small scenes that were used go into the image's `ProductInfo`.

## What the image code has, and what V1 adds

**There already:**

- time, path speed, direction and side in `SarGeometry`;
- `DistantContributions`: contributions for a row other than the one being traced. A row is finished only after all of them are in. Slice S4 tests this without any vehicle. V1 does not need it, because each vehicle keeps its own sums.

**V1 added** the duration, the optional `ITargetSource` of `SarImager`, waiting vehicles, and the echoes of moving vehicles inside the area with their smear. This changes the public API.

**How V1 draws a moving vehicle** (`MovingVehicles`, `EchoRuns`):

- **A grid of rays of its own in each step,** with the density of the image's first rays and at least 16 by 16 (start value). Each ray that meets the vehicle gets a second one that asks whether the static scene hides the place. The lines of the static scene are traced as before and do not know the vehicle, so nothing around it changes.
- **The echo of a ray is spread along the straight line** between its places at the start and the end of the step, widened by the strip of surface that the ray stands for. Otherwise gaps would open between two rays. In slant range its energy is divided by the area of the pixel in its middle; the static scene does that for each column, but the echo of one ray is hardly wider than a pixel.
- **Before the first block all vehicles are traced,** several at a time but each by one thread. Their sums are integers and are added to a row before it is finished. Neither the order nor the number of threads changes a bit.
- **Heights:** the tops of all vehicles count for the choice of the area, waiting and moving ones, a moving one with its highest moment. The rays start above the highest place of the scene and of the vehicle.
- **A moving vehicle beside the terrain** has no echo in the steps in which there is no ground below it.
- **Only a vehicle whose echo would touch the image** counts for the limit, the memory and the notice.

- **`0.1.0` has none of it,** also not the notice `sar.moving-not-drawn`. Its guide says that moving vehicles are not drawn (decided 2026-12-23).
- **V1 alone has no shadow and no vehicles from outside the scene.** Both belong to V2 and are built.

### Measured

**The wider search area, 2026-12-27:** one image of 1 x 1 km at the test place, 0.5 m pixels, 12 threads, radar 3,000 m high and 10 km away at 100 m/s. "Before" is the branch before the review's corrections. Each time is the median of 20 images from two programs, without the first image of each imager:

| Ground vehicles for each square kilometre | Exposure | Before | Now | Change |
| --- | --- | --- | --- | --- |
| 0.05 (usual) | 2 s | 2.01 s | 2.06 s | +2.7 % |
| 0.05 (usual) | 32 s | 2.03 s | 2.05 s | +0.9 % |
| 8 | 2 s | 3.14 s | 3.21 s | +2.2 % |
| 8 | 32 s | 5.96 s | 5.99 s | +0.6 % |

The last row has 10 images from one program: other work started on the computer during the second round of "before", which made it slower, so that round is left out for both.

With 8 vehicles and 32 s the first image takes 49 to 54 s instead of 38 to 39 s, and the second one 25 s instead of 6 s: the wider area needs more routes than `WorldOptions.MaxCachedRouteBytes` keeps (128 MB). With 1 GB the first takes 36 to 40 s and the second 6 s.

**The drawing itself, with made-up vehicles, 2026-12-27:** the same place, 2,000 x 2,000 pixels of 0.5 m, the usual exposure of about 2 s, speckle and double reflections on, .NET 10. Three processes for each row in alternating order, no other booked run beside them. Medians of the five images after the first; the range is over all 15. No image named a vehicle as left out.

| Moving vehicles | Time | Processor time per image |
| --- | --- | --- |
| No source | 1.79 s (1.65 to 2.66) | 20.5 s (19.8 to 24.6) |
| 1,000 in the image, 14 m/s, one lorry for every six cars | 4.04 s (3.90 to 5.08) | 50.3 s (49.3 to 53.3) |
| 10 from outside | 3.30 s (3.19 to 3.51) | 23.0 s (22.2 to 24.2) |
| 50 from outside | 9.39 s (9.14 to 10.04) | 32.9 s (31.8 to 34.0) |

- **1,000 vehicles take about 2.5 times the processor time.** Each small scene adds about 0.15 s. The guide has these figures.
- They replace the 1.8 times and 0.3 s of the older measurement below, which ran beside other programs and with older code.

**Older measurement of the drawing itself:**

One image of 1 x 1 km at the test place on 2026-12-23, with V1 on its branch:

- **Settings:** 2,000 x 2,000 pixels of 0.5 m, radar 3,000 m high and 10 km away, 100 m/s, exposure 2.14 s in 16 steps. Double reflections and speckle on, usual limits.
- **Machine:** Intel Core i7-12700K, Windows 11, shared with other programs, below normal priority. **Compare these times only with each other.** The processor time varies least.
- **Runs:** five images per process; the table has the later four, and the range over the processes. "Usual" is the simulated world with its start density. The rows with numbers use made-up traffic at 14 m/s, one lorry for every six cars, whose echoes all fall inside.

| Moving vehicles | Processes | Time, medians | Processor time per image | Peak working set |
| --- | --- | --- | --- | --- |
| No source | 3 | 7.6 to 9.7 s | 22.5 to 24.8 s | 1,069 to 1,201 MB |
| Usual (none in this area) | 2 | 7.3 to 7.4 s | 22.3 to 24.5 s | 1,169 to 1,195 MB |
| 10 | 1 | 8.0 s | 23.3 to 24.6 s | 1,186 MB |
| 100 | 1 | 8.3 s | 24.8 to 28.1 s | 1,147 MB |
| 1,000, first version | 4 | 16.2 to 19.3 s | 49.1 to 52.1 s | 1,152 to 1,251 MB |
| 1,000, without rays into the ground | 3 | 13.0 to 13.3 s | 41.8 to 43.9 s | 1,159 to 1,203 MB |

- **Usual traffic costs nothing measurable per image.** Only the first image at a new place waits 3.4 to 3.8 s for the source, which loads the roads.
- **1,000 vehicles take about 1.8 times the processor time,** 2.1 times in the first version. The difference in memory is smaller than that between two runs.
- **Where it goes:** the vehicles need 22.1 million rays, and 20.1 million more ask whether the scene hides the place (34.0 and 29.9 in the first version). The whole static image needs 24.5 million. The phase of the vehicles lasts 5.3 to 5.6 s, that of the image lines 5.1 to 5.9 s. Building the vehicles' search trees takes 0.2 s.
- **What was saved:** the box of a vehicle reaches into the ground, so that no gap opens on a slope. The first version aimed rays at that part too. Now they end 0.05 m (start value) below the lowest ground at the vehicle.

**Vehicles from outside the scene,** measured the same evening with the same settings, one process of five images for each row:

| Vehicles | Small scenes | Time, median | Processor time per image | First image of the process | Peak working set |
| --- | --- | --- | --- | --- | --- |
| No source | 0 | 7.6 s | 22.9 to 24.2 s | 17.5 s | 1,122 MB |
| Usual (3 in the search area, all waiting) | 0 | 8.0 s | 23.1 to 24.2 s | 18.7 s | 1,436 MB |
| A hundred times as many (208 in the search area, 50 of them moving) | 3 | 8.6 s | 24.7 to 26.4 s | 50.6 s | 1,987 MB |
| Made-up traffic, 10 from outside | 10 | 10.8 s | 28.1 to 29.4 s | 21.6 s | 1,150 MB |
| Made-up traffic, 60 from outside, 10 left out | 50 | 22.8 s | 45.7 to 47.2 s | 30.5 s | 1,336 MB |

- **Each small scene adds about 0.3 s,** most of it for loading. The limit of 50 costs about 15 s.
- **The first image at a new place** waits for the source: 1.4 s more for the search area with usual traffic, 8.0 s with a hundred times as many vehicles. The rest of the 50.6 s was not split up; the source plans a route for every vehicle, also for the scene itself.
- **The search area at a new place,** in a new process with the map files on disk: 3.4 to 3.6 s for 18.8 square kilometres. An area as large as for an aircraft at 100 m/s and 100 km away, 655 square kilometres, took 8.0 and 11.0 s; one for 200 m/s, 117 square kilometres, 6.5 s.

**The shadow,** measured the same evening after it was built, with the same settings and one process for each row:

| Vehicles | Time, median | Processor time per image | Peak working set |
| --- | --- | --- | --- |
| No source | 7.5 s | 23.0 to 24.7 s | 1,126 MB |
| 1,000 | 13.8 s | 44.7 to 46.0 s | 1,225 MB |
| 60 from outside, 10 left out | 23.8 s | 47.7 to 49.1 s | 1,333 MB |

- **For 1,000 vehicles that is 0.5 to 0.8 s more** than the 13.0 to 13.3 s before, and about 2 s more processor time. The two were not measured side by side, so the difference is rough.
- **Its memory** is about 20 MB for 1,000 vehicles, calculated from the lines they cross.

## Limits

- **The image is a snapshot.** All lines share one exposure around the time of the request. A real radar images 1 km of path in some seconds, one part after another, so there vehicles in different parts belong to different moments.
- **Every moment of the exposure counts equally**, and each moment of a vehicle contributes to the line on which its echo lands.
- **Hiding is judged from the station of the line on which the vehicle truly stands** at that moment, at a right angle to the path, like everything else in the image. The real radar sees it from slightly different sides during the exposure (1.2 degrees in the example).
- **The pulse rate is taken as high enough for every speed.** Real radars confuse high speeds with low ones; that is not modelled.
- The vehicle is rigid. Turning wheels and vibration are left out.
- The virtual path is straight and level, and so is its speed constant.
- The rule describes a processor that corrects nothing for moving targets, which is the usual product.
- A vehicle driving behind a building during the exposure is handled correctly in whole time steps.
- **An exposure above 32 s is shortened for the vehicles,** see above.
- **A vehicle from outside the scene is not hidden by another moving vehicle,** only by waiting ones and by the static scene. A lorry overtaking a car there leaves the car's echo in the image.
- **At a bend in a road the echo jumps.** A road in the map is a chain of straight pieces, and a vehicle changes its direction at once where two of them meet. Checked on two vehicles in an image of the test place, 10 km away at 100 m/s:
  - A lorry at 19.0 m/s turns by 2.9 degrees. Its speed away from the radar falls at once from 1.57 to 0.61 m/s, and its echo jumps by 97 m. Before and after, it moves 2.3 m in each time step.
  - A car at 17.0 m/s turns by 5.0 degrees. It drives almost straight away from the radar, so this changes only 0.10 m/s, and the echo jumps by 10 m.
  - The one time step with the bend spreads its echo over the whole jump, as a faint line. A real driver steers through the bend, and the echo would be spread more evenly.
- **A shadow on a slope can be slightly too large,** because there the vehicle counts as an upright box up to its highest corner.
- **A moving vehicle has no double reflections,** see "Drawing".
- **A vehicle on a bridge stands on the terrain below it,** as in MTI, because its source says only that it stands on the ground. The deck can hide it.
- **The climb of a road** comes from the terrain where that is a ground model, for `Sar` and `Mti` by one rule: [page 58](58-climb-of-roads.md). On a surface model a vehicle counts as driving level, and its echo is displaced wrongly by about *radar height · slope · speed / V*: 21 m for a radar 3,000 m up at 100 m/s and a vehicle at 14 m/s on a slope of 5 percent.
- **A vehicle longer than about 20 m** from an application's own source can be missed by the search if only its end reaches into the image: the search has room for 10 m from the middle to a corner. The limit is like that for vehicles higher than 10 m, whose shadow can be missing.
- **Three rare cases at the edge of what is possible:**
  - In slant range, an echo almost directly below the aircraft can be too faint, if a step of the exposure begins nearer to the radar than the ground is.
  - A vehicle that crosses the path below the aircraft can count in the notice for steps that no ray reaches.
  - An image just below `MaxRays` is refused when a vehicle from outside would exceed it, even if that vehicle would then be left out for lack of memory.
- **A vehicle on higher ground than the image can be missed by the search,** because the search area is calculated on level ground. Ground 100 m higher needs about 30 m more. It matters only at the edge of the search area, for vehicles close to 36 m/s.

## Idea for later, not decided

**Smoother bends:** a vehicle steers through a bend over some metres instead of turning at one point. That would spread its echo as in reality. It changes the routes of the simulated world, and so MTI as well.

## Rejected alternatives

| Alternative | Reason |
| --- | --- |
| Draw vehicles in place and shift them in the finished picture | Loses hiding by buildings and the shadow that stays behind |
| Simulate the raw signal for vehicles only | Exact, but a second imaging chain; the rule reproduces its result to within the smear's edge |
| First-order formulas only | Same cost, but no acceleration and no range shift: 50 m in the example |
| Always 17 moments | Above about 8 s of exposure a vehicle turns corners between two of them |
| As many moments as the exposure needs, without an end | 310 for the 155 s above, and each vehicle is traced once for each |
| Trace windows of the image once for each step, for the shadow | Up to 64 times the rays in the windows, and `LineTracer` would have to leave parts of a line out, for the same picture. This was the plan until 2026-12-23 |
| Vehicles from outside on bare terrain, without buildings | Cheaper, but a vehicle hidden behind a house would shine, and in a larger image of the series it would not |
| One scene for the whole search area | 16 times the area for a few vehicles |
| The memory left over by the threads | Which vehicles are drawn would depend on the computer |
