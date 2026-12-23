# Simulation

classification: [ATTN-PUBLIC]

- **Scope:** How does the world run, repeatably, around several aircraft and for concurrent requests?
- **Keywords:** simulation, World, seed, repeatable, region, radius, overlap, concurrency, time, Philox, trips, flight loops, targets, props
- **Status:** forge: active
- **Updated:** 2026-12-23
- **Sources:** [requirements, "World"](../../../../docs/02-requirements.md); Salmon et al. 2011 and .NET documentation, linked in place, read 2026-12-22; arithmetic on this page

Approved on 2026-12-22.

## The world is a function, not a loop

The state of every target and every weather cell is computed directly from **seed, place and time**. There is no tick, no list of living objects and no background thread.

The usual design steps a mutable world forward and takes snapshots. It was rejected because it conflicts with each requirement:

| Requirement | Stepped world | World as a function |
| --- | --- | --- |
| Repeatable from a seed | Depends on start time, step length and the order in which aircraft were added | Depends on seed, time and data only |
| Overlapping regions | Needs rules for which region owns a target | Both regions compute the same target |
| Concurrent requests | Needs locks or snapshots | Nothing to lock |
| Runs all the time | Burns processor time with no request | State is defined at every moment and costs nothing until asked for |
| A request for a past moment | Needs stored history | The same call with another time |

**What it gives up:** targets do not react to each other or to events. There are no traffic jams and no collision avoidance. If an application needs scripted or reacting targets, it adds its own `ITargetSource`; `CompositeTargetSource` combines several.

## Random numbers and seeds

A counter-based generator, Philox 4x32-10 ([Salmon et al. 2011](https://www.thesalmons.org/john/random123/papers/random123sc11.pdf)). It computes the n-th number directly from a key and a counter, without a sequence, so results do not depend on the order of calls or the number of threads. The key comes from the seed and a purpose ("ground targets", "speckle"), the counter from stable identities such as cell, target and trip.

`System.Random` was rejected: it is a sequence, so any change in call order changes everything after it.

**How a key is made** (settled in slice S3; a change alters every random result):

1. The purpose is a fixed ASCII text. Its FNV-1a hash with 64 bits, low word first, gives the counter `(hash low, hash high, 0, 0)`.
2. The seed gives the key `(seed low, seed high)`.
3. The first two words of Philox 4x32-10 for this counter and key are the new key.
4. Where a key contains more than seed and purpose, such as the radar's position and the time of a measurement, each further block of four words is the counter of one more such step, with the previous key. Numbers of type `double` enter with their 64 bits, low word first, and negative zero as zero; times as UTC ticks.
5. The key of a measurement takes two such blocks: first latitude and longitude, then height and time. The longitude is first brought into the range from -180 up to but not including 180, so that one place has one key.

A key is used either to make further keys or to draw numbers, never for both. A plain exclusive-or of seed and hash was rejected: for any two purposes there are pairs of seeds that give the same key.

**There are two kinds of seed: what exists, and how it is measured.**

| Seed | Set in | Drives | Does not touch |
| --- | --- | --- | --- |
| World seed | `WorldOptions.Seed` | Targets, trips, flight loops, trees, parked cars | Building heights, roofs, bridges, water levels |
| Weather seed | `WeatherFieldOptions.Seed` | Rain areas and storm cells | Everything else |
| Measurement seed | The request, optional, default 0 | Speckle, detection, measurement errors | What exists |

- The weather has its own seed because `Weather` works without `World`. An application normally gives both the same value; the purpose in the key keeps them independent.
- The key of a measurement also contains the radar's position and the time. So two images taken at different moments differ in speckle even with the same measurement seed, and the same request repeats exactly. Images of one series share the key of the first image, so that speckle continues across their edges.
- `ProductInfo.Seeds` lists each seed that had an influence, with its purpose. Every source reports its own; a composite source reports all.

## Aircraft and regions

```csharp
public sealed record RadarPlatform(string Id, ITrajectory Trajectory, double RegionRadiusMetres);

public interface ITrajectory { PlatformState At(DateTimeOffset time); }   // position, velocity, heading

public sealed class RadarWorld : IPlatformSource, ITargetSource, IPropSource {
    public RadarWorld(WorldOptions options, IMapSource? map = null);
    public void AddOrUpdate(RadarPlatform platform);
    public bool Remove(string platformId);
}
```

- **Decided:** the application may supply positions over time, or use the built-in patterns (racetrack and waypoints).
- The set of aircraft is replaced as a whole on each change, so a running request keeps the set it started with.
- A region is a **window onto one shared world**, not a world of its own. Two aircraft whose regions overlap see the same target, with the same identity, at the same place.
- A request is made for one aircraft and sees only that aircraft's region. Adding a second aircraft therefore never changes the first one's results.
- As an aircraft moves, its window moves. Targets come into view at the edge; none is created or destroyed.

### What the region limits

The region's radius is a distance **on the ground** from the point below the aircraft. It is never turned into a slant range: 10 km on the ground are 11.18 km of slant range from 5 km height. Each target, block sample and corner is tested by its own distance on the ground. A sector without a farthest range therefore has spokes up to the slant range of the region's edge at sea level, on a sphere (with a radius of 400 km and a radar at 10 km this is 250 m more than *√(radius² + height²)*), and MTI has no range limit besides the region. A beam that points far up covers less ground on the same slant range, so it ends before the region's edge.

| Request | Rule |
| --- | --- |
| MTI, weather, PPI | The range is cut at the region's edge, with the notice `range.clipped-to-region` |
| SAR | The whole area must lie inside the region; otherwise the request is refused, naming the distance by which it is exceeded. A partly empty image would be hard to tell from a real one |
| Any request with a `PlatformState` instead of an aircraft identity | There is no region. A maximum range must be given, and only the limits of the product apply |

## Targets

The interface `ITargetSource` is defined in [20-shared-types.md](20-shared-types.md). `Mti` and `Sar` both use it, so a vehicle in an MTI scan and in a SAR image of the same moment is the same vehicle.

The Earth is divided into fixed cells. Each cell is the home of a number of targets per type (air, ground, maritime), drawn from the seed, the cell and a configurable density. How a target moves depends on its type.

### Air targets: closed flight loops

An aircraft cannot wait or turn on the spot. So it flies a closed loop without end:

1. The generator places 4 to 8 points around the home point, in order of their bearing, so the loop does not cross itself.
2. Straight legs join them. Each corner is replaced by an arc that touches both legs. Its radius is *v² / (g · tan β)*, with speed *v* and bank angle *β*: at 230 m/s and 25 degrees, 11.6 km.
3. If a leg is too short for its two arcs, the next draw is tried. After 8 draws the loop is a circle with that radius.
4. The position at time *t* is the point at distance *(s₀ + v · t)* along the loop, counted around it. *v* is constant.
5. The altitude follows one sine wave per loop.

Position, heading and speed are therefore continuous at every moment, and the turn rate never exceeds *v / radius* (1.14 degrees per second in the example). The bank angle jumps, which no product shows. Loops come in two sizes, local and long; seen from one region, a long loop looks like through traffic.

Numbered trips with a shared velocity at each end were considered. They never repeat, but their speed varies along the way without a simple bound.

### Ground and maritime targets: numbered trips

Time is divided into periods of fixed length *P*, offset per target. For every period number *k* the generator gives a point A(k). During period *k* the target travels from A(k) to A(k+1).

**Every trip must be possible and fit its period**, without asking the neighbouring trip. This is ensured before any point is drawn:

1. **The home network** is the roads, or the water, within the reach around the centre of the home cell. It is loaded whole and does not depend on the request. Routes never leave it.
2. Each target has a **home point** H in it, drawn once from the points inside its cell.
3. **The allowed points** are those that can be reached from H within a share *q* of the period, and from which H can be reached within *q*. Both directions count, so one-way streets and dead ends are covered.
4. A(k) is drawn from the allowed points, in the order of their identities, **from target and *k* only**.

So any A(k) and A(k+1) are connected, at worst through H, and the fastest route takes at most *2q*. Nothing has to be redrawn. Period *k − 1* and period *k* therefore calculate the same point, whichever is asked for first. If only H is allowed, the target stays there.

Drawing a nearer destination for a route that is too long was the first proposal and is dropped. It changed the end of one trip but not the start of the next, so the target would have jumped.

- The position at any time needs only two points and one route, however long the simulation has run.
- **Motion:** the target follows the route with the speed of each stretch times a factor that rises evenly from 0 to 1 at the start and falls to 0 at the end, over 20 s on land and 60 s on water (shorter routes: over their whole length). That adds exactly this time to the trip. Then it waits until the period ends. Waiting gives parked vehicles and moored vessels.
- **Ground:** *q* = 0.4 *P*. A trip takes at most 0.8 x 1,200 s + 20 s = 980 s, so at least 220 s of waiting remain.
- **Maritime:** *q* = 0.2 *P*, because tight arcs may slow a vessel to half its speed: at most 2 x 0.4 x 3,600 s + 60 s = 2,940 s of 3,600 s. Where half speed is not enough, the arc is made tighter.
- **The options are checked** when the world is created: twice *q*, twice again for vessels, plus the time for starting and stopping must fit the period. With the start values the shortest period is 20 s / 0.2 = 100 s for ground targets and 60 s / 0.2 = 300 s for vessels. A shorter one is refused with `ArgumentException`, naming the option: at 60 s a trip could take 68 s.
- **Accepted simplification:** at a junction the heading may jump, and where the road class changes, the speed may. The position never does.
- Finding all targets in a region means looking at the cells whose centre lies within the region plus the reach.

| Type | Points | Route | Heading |
| --- | --- | --- | --- |
| Ground | Nodes of the road network | **Fastest** route by travel time on roads, one-way streets respected, speed by road class | Along the road; it may jump at a junction |
| Maritime | Water areas | Fastest path that stays on water, corners rounded; down to half speed where the arc is tight | Continuous under way; a new course is taken while stopped |

- A route is a pure function of its inputs. It is cached for speed, and losing the cache changes nothing.
- Without map data there are no ground or maritime targets. The result then carries a notice such as `roads.unavailable`; an empty answer is never left unexplained.

### Start values

Invented for a plausible picture, not taken from statistics. All are options.

| | Air | Ground | Maritime |
| --- | --- | --- | --- |
| Home cell | 100 km | 10 km | 20 km |
| Density | 0.0005 per km² | 0.05 per km² | 0.01 per km² of water |
| In a region of 100 km radius | about 16 | about 1,570 | by water area |
| Speed | 60 to 250 m/s | Road class, up to 36 m/s | 2 to 15 m/s |
| Reach | 30 km local, 300 km long | 10 km | 20 km |
| Period | - | 20 min | 60 min |

**Cost, the weakest point of this design.** Finding a road route for every ground vehicle in a region of 100 km radius (31,400 square kilometres) is expensive the first time, and the road data itself is large. Limits: only cells near the requested sector are evaluated, trips are short, density has a cap per cell, and routes are computed in parallel and cached. The first slice with ground targets measures this before other work depends on it.

**Ground targets: height, bridges and tunnels** (decided 2026-12-22, slice W2). `World` has no terrain and the map gives no heights, so a ground target says that it stands on the ground (`Target.StandsOnGround`, height 0), and whoever has terrain puts it there. A height from a second terrain would never fit the one the radar compares with. Limits:

- On a bridge the vehicle stands on the ground or water below: a few metres too low.
- On a surface model it stands on the surface, so in a town it may stand at roof height.
- The climb rate is 0.
- A vehicle in a tunnel is not returned. Tunnel roads stay in the network, so that routes are not cut or sent over a pass; no trip ends inside one.

**A time limit protects the first scan.** `WorldOptions.RouteTimeout` (start value 30 s) ends a request whose routes are not ready with `DataUnavailableException`, marked as worth trying again. Finished routes stay in the cache, so the next attempt continues from there. A scan with some vehicles missing is never returned: the same request would then give different answers.
If it is too slow, the fallback is a fixed set of routes per cell that targets share, which keeps the design and reduces variety.

**Further start values of the air part** (chosen in slice W1; no source gives them, and all may change):

- Corners of a loop: one in each slice of the circle around the home point, at 0.5 to 1 times the reach. One loop in 4 is long (`LongLoopShare`).
- Mean height 2,000 to 11,000 m above mean sea level, swinging up to 500 m. Bank angle 25 degrees.
- Cells: bands of latitude, each cut into a whole number of columns. The count of a cell is density times area, rounded up or down by a draw; at most 1,000.
- Size: length 8 to 70 m, width 0.8 to 1.1 of it, height a quarter of it.
- A path is laid out in a plane around its centre (distances and directions from the centre are true). On a loop of 300 km the speed over the ground differs from *v* by less than 0.05 %.
- Waypoint loops pass inside their waypoints by an arc; a racetrack turns right. A route whose legs are too short for the arcs is refused.
- Air targets know no terrain, because `World` has none: between 1,500 and 11,500 m, one can be inside a high mountain. Accepted as a simplification; MTI counts a target below the terrain as hidden.
- Trajectories: radii, legs and waypoints up to 1,000 km.

**Further start values of the ground part** (chosen in slice W2; no source gives them, and all may change):

- Roads and speeds in m/s: motorway 36, trunk 28, primary 22, secondary 19, tertiary 17, motorway_link 16, trunk_link 14, unclassified 13, primary_link, secondary_link, residential and road 11, tertiary_link 9, service 6, track 5, living_street 3. Other ways are not driven. Access restrictions are not in the map data and are not respected.
- Vehicles: cars of 4.5 x 1.8 x 1.5 m; 15 in 100 are trucks of 16.5 x 2.55 x 4 m (`TruckShare`). A cell without a road node inside it has none.
- **One-way roads and dead ends:** a vehicle never turns round against the traffic. A point is a destination only if it can be reached and left again the legal way, so one-way roads cut at the edge of the reach are never driven into. A vehicle whose home point has no such other point stands there for good.
- Routes of equal time, and the order of roads and nodes, are decided by the positions of the nodes. Lengths are taken in a plane per cell and travel times in whole milliseconds.
- A vehicle that is in a tunnel at any of the times of a request is left out of it.
- **Memory bound.** Road networks and allowed points share one cache of at most `MaxCachedRoadBytes` estimated bytes (start value 256 MB), and planned routes have their own of at most `MaxCachedRouteBytes` (128 MB); in each the least recently used goes first. A request whose routes are all kept builds no network, and whenever a network is at hand the trips after the ones asked for are planned too. A request works on 4 cells at once and a world asks the map for 2 areas at once, whatever the number of processors. So the ground targets hold at most: the two caches, 4 networks in use, 2 map requests with their network builds, and the map source's own tile cache. Besides, the vehicles of every cell asked for stay (a few hundred bytes a cell), and the result of the request. What one map request holds is set by the map source and is not yet measured.

**Further start values of the maritime part** (chosen in slice W3; no source gives them, and all may change):

- Water is read as a grid of places 50 m apart. A vessel keeps 25 m to the shore on its straight stretches and at least half of that on arcs, so narrower water than about 90 m is not used. Where two water areas meet, as two cells of the sea, their common edge is no shore. Waterway lines without an area are not water.
- A way is the shortest over the grid, then straightened where a clear line allows. It only gets shorter by this, so the bound of the trip holds.
- Speed: 2 to 15 m/s, one for each vessel; it sets how far its allowed places lie. Arcs turn by 3 degrees per second; where the legs or the shore leave less room, the radius is halved until the arc is clear, and the speed falls with it down to half.
- The water of a cell, for the density, is its navigable places. Vessels are 8 to 50 m long, a quarter of that wide and a fifth high. A moored vessel that does not move between two periods lies on a drawn course.
- Water networks and allowed places share `MaxCachedWaterBytes` (256 MB); routes of vessels have their own `MaxCachedRouteBytes`, besides those of vehicles.

## Props

```csharp
public sealed class PropSource : IPropSource {           // usable without RadarWorld
    public PropSource(ulong worldSeed, IMapSource map);
}
```

`RadarWorld` uses this class for its own `IPropSource`.

`World` also places the things that need not be exact: trees in woodland, cars in car parks and at roadsides. Their number and position come from the world seed and the `FeatureId` of the area they stand in, so they do not move between two images. They are generated per fixed cell of 100 m on the Earth and do not depend on the time or on the requested area. So neighbouring images show the same trees and cars (see [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md)). **A vehicle is either a target or a prop, never both.** Parked cars are props. A ground target that waits between two trips is still a target: MTI and SAR get it from `ITargetSource` with speed zero, and `IPropSource` never returns it. So that the two do not stand in the same place, targets wait on the carriageway, and parked cars stand beside it or in car parks, at least 10 m from any road node where a target can wait.

Objects that OSM maps individually, such as single trees and wind turbines, are placed where the map says.

`GeoSceneSource` places wind turbines and windmills itself, and `PropSource` places single trees, so nothing stands twice.

**Start values** (chosen in slice W0; no source gives them, and all may change):

- Woodland: 144 places in each cell (12 x 12, moved at random by up to 0.35 of the spacing), 8 in 10 taken; crown 4 to 8 m, height 12 to 28 m.
- A single tree of the map: crown 6 m, height as tagged but at most 50 m, else 10 m.
- Car park: stalls 2.5 m wide in rows 7 m apart along the longest side, 6 in 10 taken.
- Roadside: residential, living and unclassified roads, not on bridges; a place every 6 m on each side, 1 in 10 taken.
- Car: 4.5 x 1.8 x 1.5 m.
- Clearances: a tree not within its crown radius of a building or water, 2.5 m beside a carriageway or track, 4 m of a single tree, and in no car park. A car not within 2.25 m of a building or water, nor on any way, nor within 10 m of a node of a road that vehicles use (every `highway` but footways, paths, steps, cycleways, bridleways, pedestrian areas, corridors and platforms).
- At most 200,000 props in one request (`MaxProps`). Each prop has a fixed random rank. Beyond the limit the share of kept woodland trees is halved until the props fit; cars and single trees are thinned only if that is not enough. The notice `props.limit` states the share. Two areas with the same share agree.
- Road widths are a copy of `SurfaceRule` in `Geo`; both change together.
- Car parks are those open at ground level (`docs/03-architecture.md`, map tags).

The extent answer is 50 m for any area, without reading the map.

## Time

The application passes the time of a request or leaves it out. In that case the library reads the injected `TimeProvider`, which a test can control. Simulation time equals the time given; running faster or pausing is the application's choice of the time it passes.

## What repeatable means

| Compared | Promise |
| --- | --- |
| Same request, data, version and machine; any number of threads, any order, alone or concurrent | Identical, bit for bit |
| Same, but Windows compared with Linux, or another processor type | Can differ slightly; how much is not measured. A decision that compares a calculated number with a threshold can then differ too, for example whether a target counts as detected |
| Another library version | No promise; the version is part of `ProductInfo` |

The second row is weaker for a documented reason: `Math.Sin` and related functions call the C runtime, and "the exact result or valid input range may differ between different operating systems or architectures" ([System.Math](https://learn.microsoft.com/dotnet/api/system.math.sin)). Own versions of these functions would strengthen the promise, at the cost of speed and maintenance. Not proposed without a need.

To keep the first row, code must not sum floating-point values in an order that depends on threads. Sums run in a fixed order or use integers (see [55-sar-image-formation.md](55-sar-image-formation.md)).
