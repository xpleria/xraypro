# First request for ground targets: where the time goes

classification: [ATTN-PUBLIC]

- **Scope:** Why does the first request for ground targets at a new place take about 11 s, and what could shorten it?
- **Keywords:** MTI, ground targets, road net, first request, performance, map tiles, measurement
- **Status:** forge: active
- **Updated:** 2026-12-23
- **Sources:** own measurements on `e591116`: the demo's request, one new process per run, the map sorted beforehand, a probed copy of the sources; Intel Core i7-12700K, Windows 11, not a quiet machine
- **Sign-off:** decision below by the Orchestrator, 2026-12-23

## Split

About 11 s in all: about 3 s terrain heights (not looked at here) and 7.7 to 8.1 s roads and routes with four workers. The shares are clearest with everything one at a time (12.6 s, one run):

| Step | Time |
| --- | --- |
| Reading tile files | 0.6 s |
| Unpacking tiles | 1.9 s |
| Filtering and handing over | 1.2 s |
| Merging | 0.5 s |
| Making map objects (roads) | 2.6 s |
| Selecting | 0.3 s |
| Building the road nets | 3.8 s |
| Planning: points that can be reached | 1.3 s |
| Planning: routes | 1.0 s |

## Counts

- 66 cells, none loaded twice.
- 8,620 tile requests for 2,895 different tiles (1,458 with a file, 78 MB). Each tile is turned into road objects three times on average, and 435 to 574 are also unpacked again, because the 256 MB tile cache dropped them.
- About 6 GB allocated, about 1 s of pauses for garbage collection.
- Only two cells at a time may load and build. Inside a cell, everything after unpacking runs on one thread, and cars are planned one by one.

## What did not help

One run each for the first, two for the last:

- **More side by side:** 8 cells and 8 threads took 11.6 s for roads and routes and about 50 % more processor time.
- **Server garbage collection:** no gain.
- **Not planning the next trip in advance:** no gain.

## Three ways

Two runs each; the targets were the same in all. Run-to-run noise is about 0.4 s.

1. **One road request for all cells not yet loaded;** each cell takes its ways from it. Roads and routes 7.7 to 8.1 s before, 6.7 s after; processor time about a third less; allocation 6 to 4 GB; peak memory about 0.1 GB more. The notice "map details were ignored" then counted the wider area (39 values instead of 2).
2. **Leaner road net building:** arrays and in-place sorts instead of LINQ. About 0.4 s and 0.5 GB of allocation less; output byte for byte the same.
3. **Staged compilation off** (`DOTNET_TieredCompilation=0`, a setting of the host): the whole request 11.1 s before, 9.85 s after; output the same.

Ways 1 and 2 together were not clearly better than way 1 alone.

## Decision

- **Way 1 after `0.1.0`.** The count in the notice must stay that of the area asked for: a number for a wider area would mislead.
- **Way 2** only if it still gains something then.
- **Way 3** is not recommended to users for now, because its effect on later requests is not measured.

## Open idea, not measured

None of the three ways brings the request near 5 s. That would probably need road nets prepared when the map is sorted, which is a change of the design.
