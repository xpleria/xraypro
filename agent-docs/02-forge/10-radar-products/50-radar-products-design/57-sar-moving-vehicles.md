# Moving vehicles in SAR images

classification: [ATTN-PUBLIC]

- **Scope:** Where and how does a moving vehicle appear in a SAR image, and what must the first image already prepare for it?
- **Keywords:** moving vehicles, displacement, smear, exposure, path speed, radial speed, shadow, acceleration, margins, parked cars, ITargetSource
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [requirements, "SAR images"](../../../../docs/02-requirements.md); [plan, step 5](../20-radar-products-plan.md); Weihing et al. 2006 and two texts on shadows, linked in place, read 2026-12-22 (the first in long extracts, the other two in the parts quoted by the search service); arithmetic on this page

**Decided:** the first images show parked cars only. Moving vehicles follow in step 5 of the plan and are required before the project counts as finished. They are the same vehicles as in MTI. How this is done is proposed here.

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

For a moment *t*, let *R* be the distance from the radar to the point on the vehicle and *R′* its rate of change, both with the real motion of radar and vehicle. Then, measured from the radar's position on its path:

> along the path: s = −R · R′ / V
> closest range: R_c = √(R² − s²)

Applied to moments across the exposure, this gives the displacement, the smear, the effect of acceleration and the small shift in range together. A standing vehicle lands exactly in its true place.

**Checked in two ways.** The rule gives the published formulas for small speeds. In addition, the echo of a moving point was focused numerically with the filter for standing points, as a real processor does (wavelength 0.031 m, 2 s): the peak lies at −1,000.0 m for the first case below, and the smear of the third case measures 36 m at half height against 38 m from the rule.

### Known answers

Radar 3,000 m high, 10,000 m away on the ground, *V* = 100 m/s, *T* = 2 s.

| Vehicle | Displacement along the path | Shift in ground range | Smear along the path |
| --- | --- | --- | --- |
| Standing | 0 | 0 | 0 |
| Receding at 10 m/s | −1,000.00 m | −50.13 m | 2.00 m |
| Approaching at 10 m/s | +1,000.00 m | −50.13 m | 2.00 m |
| With the flight at 10 m/s | 0 | 0 | 38.00 m |
| Against the flight at 10 m/s | 0 | 0 | 42.00 m |
| Receding at 10 m/s, braking with 1 m/s² | −1,000.00 m | −50.13 m | 198 m |

The values hold for the middle of the exposure. The last line shows that braking and turning vehicles nearly dissolve. That is realistic and no fault.

## The exposure

```csharp
public sealed record SarExposure(
    DateTimeOffset CentreTime, double DurationSeconds, double PathSpeedMetresPerSecond);
```

- **Centre time** is the time of the request.
- **Path speed** is the aircraft's real speed over ground at that time, applied along the virtual path of [50-sar-pipeline.md](50-sar-pipeline.md). The direction along that path is the one closer to the real course; if both are equally close, the radar looks to the right.
  Using only the part of the speed that lies along the virtual path was rejected: an aircraft flying towards the area would get nearly zero and unlimited displacements.
- **Duration** follows from the resolution *ρ* along the path: *T = λ · R / (2 · V · ρ)*, from the azimuth frequency rate in the paper above. The wavelength *λ* is an option (start value 0.031 m). With the values above and *ρ* = 0.75 m this gives 2.16 s.
- In a series of images all share the exposure of the first, so an echo at a shared edge appears the same in both (see [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md)).
- An application can set the exposure itself. The product's metadata always contain it.
- If the path speed is unknown or below 20 m/s (start value), no moving vehicles are drawn, with a notice.

The exposure affects moving vehicles only. The static scene keeps the simple line-by-line geometry.

## Where the vehicles come from

`Sar` takes an optional `ITargetSource` from `Core`, the same interface that `Mti` uses. The module rule holds: `Sar` does not know `World`.

- `Sar` asks for ground vehicles with their states at 17 moments across the exposure (start value). Position, velocity and acceleration come from the same function of seed, place and time as in MTI. So both products agree by construction, not by copying.
- The region of the aircraft limits the vehicles, as in MTI.
- Without an `ITargetSource`, or before step 5 is built, the image carries the notice `sar.moving-not-drawn`.
- Vessels are an option for later: the rule is the same, but their rolling adds effects that it does not cover.

**A waiting vehicle** has speed zero and appears as a normal, sharp vehicle in its true place. It must not also appear as a parked prop; [40-simulation.md](40-simulation.md) keeps the two apart.

## Drawing

1. **Find candidates** in the search area below. Calculate for each where its echo and its shadow fall. Keep those that touch the image with either.
2. **Mark windows:** the parts of the image lines that a kept vehicle, its shadow or its reflections touch at its true place during the exposure.
3. **Trace the windows once per time step** instead of once, with all vehicles at their place at that moment and the weight 1/16 each (16 steps between the 17 moments). Everything outside the windows is traced once, as before.
4. **Hits on the static scene** go to their normal place.
5. **Hits on a vehicle** go where the rule puts them, spread evenly between the places at the start and end of the time step, so no gaps appear. A double reflection that involves a vehicle moves as a whole with it.

The vehicles form a small geometry of their own per time step, prepared by the same `IRayTracer`. The nearer hit of both geometries counts. **The ray-tracing interface needs no change**, also not for a graphics card.

### The shadow

The shadow is missing ground echo, not an echo, so **it stays at the vehicle's true place** ([Remote Sensing 13, 3012](https://www.mdpi.com/2072-4292/13/15/3012)). It is also weaker: the vehicle covers each spot only for a part of the exposure, so the ground is merely somewhat darker there ([AFIT thesis on shadows in SAR](https://scholar.afit.edu/cgi/viewcontent.cgi?article=3529&context=etd)).

Step 3 yields both without special code. Example: a car 4.5 m long at 10 m/s covers 20 m in 2 s, so a spot on its track is hidden for 0.45 s and loses about 23 percent of its brightness.

So a road in the image can show a faint dark trace on the road and the bright echo hundreds of metres away, perhaps on a roof. The guide explains this, because it looks like an error.

### Search area

The margins of page 50 do not cover displaced vehicles. The search area for vehicles is therefore larger than that for the scene, along the flight path by

> R_max · v_max / V, plus the smear 2 · v_max · T

With 36 m/s at 10.4 km and 100 m/s that is 3.8 km to each side. Only vehicles are queried there, not buildings. At the start density of 0.05 per square kilometre, a 1 km image has less than one vehicle in this strip; at a hundred times that density about 43.

- A kept vehicle outside the loaded scene may still be hidden by a building. For it, a small scene is loaded around its true place, reaching towards the radar as far as the shadow margin.
- At most 1,000 vehicles are drawn per image (start value); above that the request continues without the rest, with a notice.
- A vehicle inside the area whose echo falls outside leaves only its shadow.

## What the first image must already contain

So that step 5 adds code and changes none:

- `SarExposure` in the request and in the metadata;
- the optional `ITargetSource` parameter of `SarImager`, with the notice while it has no effect;
- accumulation that accepts a weight and a target position different from the hit's own line, which double reflections need anyway;
- a line counts as finished only after all contributions from other lines are in. Vehicles can land far away, so their windows are traced **before** the normal blocks, and their contributions are kept in a list by target line.

## Limits

- The vehicle is rigid. Turning wheels and vibration are left out.
- The virtual path is straight and level, and so is its speed constant.
- The rule describes a processor that corrects nothing for moving targets, which is the usual product.
- A vehicle driving behind a building during the exposure is handled correctly in steps of 1/16.

## Rejected alternatives

| Alternative | Reason |
| --- | --- |
| Draw vehicles in place and shift them in the finished picture | Loses hiding by buildings and the shadow that stays behind |
| Simulate the raw signal for vehicles only | Exact, but a second imaging chain; the rule reproduces its result to within the smear's edge |
| First-order formulas only | Same cost, but no acceleration and no range shift: 50 m in the example |
