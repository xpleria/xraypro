# Moving vehicles in SAR images, second part (V2)

classification: [ATTN-PUBLIC]

- **Scope:** What do shadow, double reflection and vehicles from outside the loaded scene add to a SAR image, what do they cost, and in which order should they be built?
- **Keywords:** moving vehicles, shadow, double reflection, search area, small scenes, LineTracer, V2, cost, known answers
- **Status:** forge: active, approved; built step by step
- **Updated:** 2026-12-23
- **Sources:** [page 57](50-radar-products-design/57-sar-moving-vehicles.md); the code of V1 on `slice/v1-moving`; own measurements and calculations of 2026-12-23, described below
- **Sign-off:** all five decisions below approved as proposed by the Orchestrator, 2026-12-23. What is built moves to page 57

## Proposal in short

| Order | Part | Gain for the viewer | Change in `LineTracer` | Added time |
| --- | --- | --- | --- | --- |
| 1 | Vehicles from outside the loaded scene | Large: in the example 71 % of the echoes are missing without them | None | About 0.3 s for each vehicle that needs a small scene, measured |
| 2 | Shadow | Medium: clear for lorries and slow cars, faint for fast cars | About 20 lines, unused without moving vehicles | 0.5 to 0.8 s for 1,000 vehicles, measured |
| - | Double reflection | Small: at most 1.4 times as bright, and only within about 10 degrees of four directions | None | Up to two more rays for each hit |

**Double reflection of moving vehicles should be left out** and stated as a known limit.

The example everywhere on this page: radar 3,000 m high, 10 km away, 100 m/s; image of 1 x 1 km. Then the exposure is about 2 s.

## 1. Vehicles from outside the loaded scene

**Gain.** Share of the echoes inside the image whose vehicle V1 has. Calculated with 400,000 random places and directions per row; about 100 m of loaded margin beside the image and behind it, 300 m in front:

| Vehicle | Aircraft 100 m/s | Aircraft 200 m/s |
| --- | --- | --- |
| 8 m/s (29 km/h) | 58 % | 84 % |
| 14 m/s (50 km/h) | 29 % | 65 % |
| 25 m/s (90 km/h) | 15 % | 33 % |

An image with one vehicle per square kilometre should show about one echo; at 14 m/s V1 shows 0.3. This part is also what makes image and MTI scan show the same vehicles (milestone M6).

**How:** built on 2026-12-23 and described on [page 57](50-radar-products-design/57-sar-moving-vehicles.md#vehicles-from-outside-the-scene), with the measured times.

**Cost.** Measured once at the test place, one scene after another, below normal priority:

| Small scene | First time, mean (median) | Again, mean (median) | Longest |
| --- | --- | --- | --- |
| 300 x 100 m, 30 places | 0.63 s (0.40 s) | 0.41 s (0.36 s) | 3.6 s |
| 750 x 500 m, 12 places | 1.5 s (1.4 s) | 0.85 s (0.91 s) | 2.9 s |

- 300 m towards the radar is enough for objects up to 90 m above the vehicle in the example. A lower radar or a longer exposure needs more.
- Built, a small scene costs about 0.3 s, because two are loaded at once.

## 2. Shadow

**Built on 2026-12-23** as described here; [page 57](50-radar-products-design/57-sar-moving-vehicles.md#the-shadow) has the rules and the measured times.

**Gain.** The shadow is the only sign of where a vehicle truly is. How dark it gets depends on how long a spot is hidden. Calculated for 2 s and level ground:

| Vehicle | Speed | Darker, driving along the path | Darker, driving across it |
| --- | --- | --- | --- |
| Car, 4.5 m | 3 m/s | 75 % | 100 % |
| Car | 10 m/s | 22 % | 48 % |
| Car | 20 m/s | 11 % | 24 % |
| Lorry, 16.5 m | 10 m/s | 82 % | 100 % |
| Lorry | 20 m/s | 41 % | 75 % |

The trace is about 7 m deep for a car and 16 m for a lorry, for driving along the path. With speckle, a car at 20 m/s is hardly visible. At 100 km and 15 s of exposure hardly any shadow is left.

**How: a simpler way than page 57.** The page traces windows of the image once for each step. That is not needed. A vehicle never changes *what* the radar sees of the static scene, only *whether* it sees it. So:

1. The static scene is traced once, as today.
2. For each lit interval between two rays, `LineTracer` asks at both ends in how many steps a vehicle stands in front.
3. The energy of the interval is multiplied by the visible share.

- **No rays for this question.** A vehicle is a box, so a direct calculation answers it. The steps are bits of one 64-bit number, which fits the limit of 64 steps. Two vehicles that hide the same spot in the same step count once.
- **A list per image line** says between which angles a vehicle can stand in the way. Most intervals are not in any list and cost one comparison.
- **The first leg of a double reflection** of the static scene is weakened in the same way, because it belongs to the same interval. That a vehicle can block the way back is left out.

**What changes in `LineTracer`:** an optional object with the vehicles in the constructor, and the factor in `Decide` before `Spread` and `Mirrored`. Rays, halving and layers stay. Without moving vehicles the object is null and every image stays the same, bit for bit.

**What changes in `MovingVehicles`:** a vehicle is kept if its echo **or** its shadow touches the image; V1 drops one whose echo falls outside.

**Cost.** No rays. For 1,000 vehicles and 16 steps some ten million box tests; at an assumed 20 ns each that is well below one second of processor time, against about 23 s for the image. The lists take an estimated 10 MB for 1,000 vehicles and count against the vehicles' share. Both were estimates. Built, it costs about 2 s of processor time and, calculated, 20 MB.

**Known answers:**

| Input | Expected |
| --- | --- |
| Car of 4.5 m at 10 m/s along the path, 2 s, flat ground, no speckle | Ground 22.5 % darker on average along the middle of its track, at the true place |
| The same car, 1.5 m high and 1.8 m wide | Trace 6.8 m deep, within one pixel at each end |
| Car at 0.01 m/s | The shadow of the parked car, within one pixel at its edges |
| Two cars one behind the other as seen from the radar | Ground hidden by both is weakened once |
| Vehicle whose echo falls outside; and the reverse | Shadow without echo; echo without shadow |
| Image without moving vehicles | Unchanged, bit for bit |
| 1 and 6 threads | The same picture |

**One limit:** with 16 steps, single spots on the track get 3 or 4 hidden steps, so 19 or 25 % instead of 22.5 %. The mean is right. An exact time share for each ray is possible but would not be visible.

## 3. Double reflection: leave it out

**Gain, measured with the finished code on a parked vehicle,** as the energy above that of the ground, with and without reflections. 0 degrees means the long side faces the radar:

| Direction | Car | Lorry |
| --- | --- | --- |
| 0 degrees | 1.38 times | 1.38 times |
| 5 degrees | 1.18 | 1.19 |
| 10 degrees | 1.02 | 1.02 |
| 20 to 45 degrees | 1.00 | 1.00 |
| 90 degrees | 1.36 | 1.35 |

So at best 1.4 decibels, for few directions, on an echo that is smeared as well.

**Cost:** one ray from the vehicle's wall to the ground and one back to the radar for each hit, in the worst case nearly twice the rays of the vehicles. In code it is a second version of what `LineTracer` does for the static scene. `LineTracer` itself would not change.

**Known answer, if it is wanted later:** a car at 0.01 m/s is as bright as the parked one with reflections, within 2 %, at 0, 5 and 90 degrees.

**What leaving it out means:** a car that waits and then drives off loses up to 1.4 decibels, if it stands exactly along or across the path. A fixed factor instead was rejected: it would be a number without a source.

## A saving in V1, found while measuring

1,000 vehicles need 2.1 times the processor time of the image without them ([page 57](50-radar-products-design/57-sar-moving-vehicles.md#measured)). Part of it is wasted: the box of a vehicle reaches into the ground so that no gap opens on a slope, by a quarter of its length. The rays aim at this buried part too, and the terrain then hides it.

- **Change:** aim only down to the lowest ground below the vehicle.
- **Effect, calculated for level ground:** 38 % fewer vehicle rays (19.6 instead of 31.8 million; measured are 34.0 million), and so also fewer questions whether the scene hides the place. The factor should fall from 2.1 to about 1.7. **Built and measured the same day:** 22.1 million rays, factor 1.8.
- **Risk:** the rays shift a little, so the pixels of moving vehicles change slightly. Images without them do not change. All known answers must still hold.

## Decisions, approved 2026-12-23

1. **Order:** vehicles from outside first, then the shadow. Reason: without them most echoes are missing. The two do not depend on each other.
2. **Shadow by direct calculation** instead of windows traced once for each step; page 57 changes.
3. **Double reflection of moving vehicles:** left out, page 57 and the known limits say so.
4. **At most 50 small scenes** per image as a start value.
5. **The saving in V1:** as a small change of its own on the V1 branch, before V2.

## Rejected alternatives

| Alternative | Reason |
| --- | --- |
| Subtract the hidden ground with the vehicles' own rays | No change in `LineTracer`, but their rays do not match those of the image: slow vehicles would get a noisy shadow, even below zero |
| Ask the ray tracer for each step whether a vehicle is in front | All steps would have to be prepared and kept at once; a box needs no ray tracer |

The other rejected alternatives are on page 57.
