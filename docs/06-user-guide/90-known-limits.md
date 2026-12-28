# Known limits

classification: [ATTN-PUBLIC]

- **Scope:** What can the library not do, or only roughly?
- **Keywords:** limits, accuracy, missing, not supported
- **Status:** current
- **Updated:** 2026-12-28
- **Sources:** `src/`, the module pages of this folder

**Do not use the results for navigation, safety or the design of a radar.**

Other AI models than the ones that wrote the code have read all modules; the faults they found are fixed or listed on this page.

## All products

- Echo strengths and rain are invented, not measured.
- The same inputs give the same result with the same library version and data. Between Windows and Linux results can differ slightly. In one comparison with real data (December 2026) all targets were practically the same, weather and PPI were the same, and 138 of 4 million SAR pixels differed, by 0.0005 dB.
- The height bounds of a scene made by hand (`FixedSceneSource`) hold up to 600 km from the origin of its frame. Farther out the upper bound can be too low, 22 m at 700 km.
- No downloads, no radar exchange formats, no GeoTIFF output.

## .NET 8

- .NET 8 gets no more updates from Microsoft since 10 November 2026, security fixes included. The library supports it, but cannot replace those updates.
- **Times in this guide are from .NET 10 unless a table names .NET 8.** Only SAR images were timed on both, and took about as long ([SAR](70-sar.md#time)). Targets, weather and the ground picture were not timed on .NET 8.
- In a comparison on one PC, on Windows only (December 2026), nine SAR images, four more with moving vehicles, targets, weather and the ground picture were equal in every value on .NET 8 and .NET 10. Only the size of PNG files differs; their pixels are equal.

## Real places

- Nearly all building and bridge heights are estimates.
- Without a ground model the ground is estimated from a 30 m surface model. It can be up to about 25 m too low on steep wooded hills, is too high under cover taller than 25 m, and is assumed deep in a large wood. A ground model removes all of this.
- That estimate is rough, in towns above all.
- **A bridge that crosses at a flat angle,** below about 11.5 degrees, keeps its clearance over a part of the crossing only.
- A building part that sticks out of an outline with a notch, but has all its corners inside or on it, counts as a part of that building and can replace the whole of it.
- Elevation models have no vertical walls. One terrain source serves a whole scene. The sea lies at height 0.
- The ground estimate is compared with a ground model at one real place only. Coasts, lakes, bridges and buildings made of parts are tested with made-up map data, not against reality.
- Folders with thousands of elevation files are not measured.
- Two questions about the ODbL, the licence of OpenStreetMap, are open: how exported MTI tracks and raw Ppi spokes are classed, and whether the published height and bridge rules are enough for public images (section 4.6 b). The reading is that they may be; it is not settled. [Geo](20-geo.md#duties-that-come-with-the-data) says what to avoid until then.
- A map extract may not hold the coordinates of nodes inside its ways (`LocationsOnWays`), past versions of objects (`HistoricalInformation`), or blocks packed with lzma, lz4 or zstd. Such a file is refused with a message that says so.

## SAR

- Moving vehicles are ground vehicles only, and their picture has [limits of its own](70-sar.md#moving-vehicles).
- Things narrower than half a pixel along the flight path can be missed.
- No partly transparent trees, no more than two reflections.
- The image is made from a straight, level path at right angles to the view.
- **An image placed by direction and distance:** a place where the distance only touches the terrain, without crossing it, can be missed; the request is then refused. Very far away the place can be some metres off: 3.6 m at 909 km from a radar 140 km up.
- **Very fine pixels and a very distant radar:** at 120 km a ray can lie 8 mm beside its line. With pixels of 1 cm the lines are only 5 mm apart.
- **Two separate surfaces in exactly one plane, seen almost along that plane,** can appear joined although there is a gap between them. For a radar 6,000 m up and 10 km away and a gap of 3 pixels, the plane must pass the radar within about 16 m, which is 0.08 degrees.
- **On a graphics card** single pixels can differ from the processor's image, and neighbouring images of a series need not be equal in every pixel. Tested on one NVIDIA card on Windows only ([SAR](70-sar.md#with-a-graphics-card)).
- **A graphics card that stops answering** can hold up the images that need it for 10 s or a little longer, before the processor makes them. On a machine with one processor core these are all images that use the card. They can be cancelled meanwhile. If the card's driver itself never comes back from a call, the library goes on without it, but the thread and the card's memory stay taken until the program ends.
- One image reaches at most 14 km from its anchor to each corner; in a series, every image from the point of the first.

## Ppi, weather and MTI

- **An extract ends along a border that is no rectangle;** beyond it there are heights but no map, which looks like empty land. From a circle of 10 km radius (about 300 km²) on, the report then says how much of the area has no map data. **A smaller picture is never checked.** Take an extract that reaches beyond the area.
- That notice is an estimate, and its limit comes from one extract. It is not given below 3 %, a large lake or wood that reaches over the border hides a part of the gap, and moving targets on the ground are simply missing there.
- A close picture has only the buildings on the map: a town whose buildings nobody has mapped looks like open ground.
- A wide ground picture leaves out the roads, railways, bridges, trees and cars of the map. On a ground model it has towns as areas of one height, 5 m; buildings outside mapped built-up land are missing, and woods hide nothing. A surface model is taken as it is, roofs and trees included.
- Mountains do not block the weather beam, and rain does not weaken it.
- Tracks come from the simulation and are exact. There is no tracker.
- **The climb of a road is known only on a ground model.** On a surface model the ground targets of the simulated world count as driving level, in MTI plots and in the place of a moving vehicle's echo in a SAR image. The echo is then about 21 m from its right place for a vehicle at 14 m/s on a slope of 5 percent, from a radar 3,000 m up at 100 m/s. Close to bridges and tunnels the climb is missing on every terrain, so the echo can jump there ([MTI](50-mti.md#known-limits), [SAR](70-sar.md#limits-of-moving-vehicles)).
- Very far away, a ridge can fail to hide an MTI target: the line of sight is up to 16 m too high at 400 km and 75 m at 1,000 km.
- A wide ground picture takes long: first picture 26 s, the same again 16 s, at most 2.2 GB of memory (full circle to 50 km, blocks of 50 m, real data, Intel Core i7-12700K, Windows 11, shared with other work, measured 2026-12-23). Sorting the map comes once on top. A radar that has moved needs the time of a repeat or more, because the scene is built anew for each place.
- **First and repeated requests for targets,** as the [demo](../../samples/Xpleria.Xraypro.Demo) asks them: full circle from an aircraft at 8 km, beam 2°, air targets to 100 km (13 plots, 16 tracks), ground targets and ships to 25 km (22 and 86, 2 and 5). Intel Core i7-12700K, Windows 11, a quiet machine, commit `c36bba6`, middle of three runs; memory is the greatest of the three, for the whole program.

  | Request | First | Repeated | Memory |
  |---|---|---|---|
  | Air targets | 0.08 s | 0.01 s | 0.1 GB |
  | Ground targets | 10.3 s | 0.9 s | 1.5 GB |
  | Ships | 9.2 s | 0.9 s | 1.1 GB |

  First means: the map is sorted, the program is new and has loaded nothing. The operating system may still hold the files in memory from an earlier run, so a first request after starting the PC can take longer. The first request loads the roads or the water around the area piece by piece and computes the heights; later requests find both in memory. Ground targets and ships were each measured in a program of their own; asked in one program, the second is faster.
- **Weather scans,** as the demo asks them: full circle to 100 km from an aircraft at 8 km, elevations −3° to +6°, beam 3°, blocks of 1 km (240 spokes). The same machine, quiet, commit `1a34c97`, 2026-12-24, seven new programs; the middle, and the least to the most, in seconds. Memory is the greatest, for the whole program.

  | Request | Time | Range |
  |---|---|---|
  | First | 0.73 s | 0.46–0.95 s |
  | Second | 0.33 s | 0.21–0.74 s |
  | Tenth | 0.23 s | 0.22–0.23 s |

  Memory: 0.1 GB. The first requests differ because .NET compiles often used code a second time, faster, while the program already runs; by the tenth request the time was settled.
- A scan is one moment; the turning of the antenna is not simulated.
- The first request for ground or maritime targets in a wide area can be refused once ([ask again](80-web-backend.md#ask-again)).
