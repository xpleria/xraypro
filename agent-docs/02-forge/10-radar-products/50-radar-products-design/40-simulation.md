# Simulation

classification: [ATTN-PUBLIC]

- **Scope:** How does the world run, repeatably, around several aircraft and for concurrent requests?
- **Keywords:** simulation, World, seed, repeatable, region, radius, overlap, concurrency, time, Philox, trips, targets, props
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [requirements, "World"](../../../../docs/02-requirements.md); Salmon et al. 2011 and .NET documentation, linked in place, read 2026-12-22

Proposed.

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

## Random numbers

A counter-based generator, Philox 4x32-10 ([Salmon et al. 2011](https://www.thesalmons.org/john/random123/papers/random123sc11.pdf)). It computes the n-th number directly from a key and a counter, without a sequence, so results do not depend on the order of calls or the number of threads. The key comes from the seed and a purpose ("ground targets", "speckle"), the counter from stable identities such as cell, target and trip.

`System.Random` was rejected: it is a sequence, so any change in call order changes everything after it.

## Aircraft and regions

```csharp
public sealed record RadarPlatform(string Id, ITrajectory Trajectory, double RegionRadiusMetres);

public interface ITrajectory { PlatformState At(DateTimeOffset time); }   // position, velocity, heading

public sealed class RadarWorld : IPlatformSource, ITargetSource {
    public RadarWorld(WorldOptions options, IMapSource? map = null);
    public void AddOrUpdate(RadarPlatform platform);
    public bool Remove(string platformId);
}
```

- The application may supply its own trajectory or use the built-in ones (racetrack and waypoints).
- The set of aircraft is replaced as a whole on each change, so a running request keeps the set it started with.
- A region is a **window onto one shared world**, not a world of its own. Two aircraft whose regions overlap see the same target, with the same identity, at the same place.
- A request is made for one aircraft and sees only that aircraft's region. Adding a second aircraft therefore never changes the first one's results.
- As an aircraft moves, its window moves. Targets come into view at the edge; none is created or destroyed.

## Targets

The Earth is divided into fixed cells. Each cell is the home of a number of targets per type (air, ground, maritime), drawn from the seed, the cell and a configurable density.

**Movement as numbered trips.** Time is divided into periods of fixed length, offset per target. For every period number *k* the generator gives a point A(k) near the home cell. During period *k* the target travels from A(k) to A(k+1).

- The position at any time needs only two points and one route, however long the simulation has run.
- Consecutive trips join, because each starts where the last one ended.
- A target that arrives early waits. Parked vehicles and moored vessels come about that way.
- Points lie within a fixed reach of the home cell. Finding all targets in a region therefore means looking at the cells within the region plus that reach.

| Type | Points | Route |
| --- | --- | --- |
| Air | Airspace, at altitude | Smooth curve with bounded turn rate |
| Ground | Nodes of the road network | Shortest path on roads, one-way streets respected, speed by road class |
| Maritime | Water areas | Path that stays on water |

- A route is a pure function of its inputs. It is cached for speed, and losing the cache changes nothing.
- Without map data there are no ground or maritime targets. The result then carries a notice such as `roads.unavailable`; an empty answer is never left unexplained.

**Cost, the weakest point of this design.** Finding a road route for every ground vehicle in a region of 100 km radius (31,400 square kilometres) is expensive the first time, and the road data itself is large. Limits: only cells touched by the requested sector are evaluated, trips are short, density has a cap per cell, and routes are computed in parallel and cached. The first World slice measures this before other work depends on it. If it is too slow, the fallback is a fixed set of routes per cell that targets share, which keeps the design and reduces variety.

## Props

`World` also places the things that need not be exact: trees in woodland, cars in car parks and at roadsides. Their number and position come from the seed and the `FeatureId` of the area they stand in, so they do not move between two images. Objects that OSM maps individually, such as single trees and wind turbines, are placed where the map says.

## Time

The application passes the time of a request or leaves it out. In that case the library reads the injected `TimeProvider`, which a test can control. Simulation time equals the time given; running faster or pausing is the application's choice of the time it passes.

## What repeatable means

| Compared | Promise |
| --- | --- |
| Same request, data, version and machine; any number of threads, any order, alone or concurrent | Identical, bit for bit |
| Same, but Windows compared with Linux, or another processor type | The same targets, identities and random draws. Numbers equal within a tolerance. A decision exactly at a threshold can differ in rare cases |
| Another library version | No promise; the version is part of `ProductInfo` |

The second row is weaker for a documented reason: `Math.Sin` and related functions call the C runtime, and "the exact result or valid input range may differ between different operating systems or architectures" ([System.Math](https://learn.microsoft.com/dotnet/api/system.math.sin)). Own versions of these functions would strengthen the promise, at the cost of speed and maintenance. Not proposed without a need.

To keep the first row, code must not sum floating-point values in an order that depends on threads. Sums run in a fixed order or use integers (see [50-sar-pipeline.md](50-sar-pipeline.md)).

## Left for part B

- Densities, speeds and altitudes per type, and their sources.
- Period lengths, cell sizes and reach, after the first measurement.
