# First real image: positions, time and look

classification: [ATTN-PUBLIC]

- **Scope:** Does the first image of a real place show things where the map has them, how long does it take, and which brightness values change after it?
- **Keywords:** S8, M2, first image, test block, position, wall foot, double reflection, eleven walls, look, time, memory
- **Status:** forge: active
- **Updated:** 2026-12-23
- **Sources:** images made with the sample [Xpleria.Xraypro.Sar.Demo](../../../samples/Xpleria.Xraypro.Sar.Demo/README.md) at `e0535e1`; own measurements

## Result so far

- **Position: seven of eleven walls lie within 0.11 m of where they belong.** The other four are explained by the place itself: the line is right, but it is not the line of the ground at that wall. No fault was found in the base heights or in the double reflection.
- **Direction and sides are right:** north is up, nothing is mirrored, and shadows fall away from the radar.
- **Look: `visual/2`,** with darker walls and brighter streets than `visual/1`.
- **Time:** a first image of 0.5 m takes 25 to 29 s, a repeated one 9 to 11 s. Loading, not imaging, sets the peak memory.
- **Adjoining squares match:** pixels with a series, content without one. One fault was found and corrected: five estimated roof heights differed between free requests.

## What was imaged

The approved test block, 1 x 1 km around 47.651 north, 9.481 east, on DGM1 with trees and cars. The radar is 10 km to the west at 3,000 m above sea level. Seed 1, profile `visual/1`.

## How the positions were measured

The foot of a wall that faces the radar is a sharp line in the double reflections. In the finished image it cannot be seen, because the whole strip of the wall is white.

1. Two images of 0.25 m without speckle, one as usual and one with `SarOptions.MaxReflectionMetres = 0`. Their difference holds only double reflections.
2. **Seen:** the distance of that line from the wall on the map. Plus is away from the radar.
3. **By height:** the distance it should have, because the ground there is higher or lower than the image's reference height of 399.81 m. It is calculated from the DGM1 file itself, outside the library, as *(reference − ground) · 0.26*.

The walls were chosen by shape. Both rounds needed a wall across the beam: the first at least 14 m long with 12 m free of buildings in front, the second at least 10 m long with 40 m free and level ground.

## All eleven walls

| Building | Round | Seen (m) | By height (m) | Difference (m) | |
| --- | --- | --- | --- | --- | --- |
| `way/97758911` | 2 | −0.28 | −0.27 | −0.01 | |
| `way/93784329` | 2 | −0.81 | −0.80 | −0.01 | |
| `way/97758878` | 2 | −0.27 | −0.25 | −0.03 | |
| `way/97758917` | 2 | −0.06 | −0.10 | +0.05 | |
| `way/268721611` | 1 | +0.10 | +0.06 | +0.05 | |
| `way/97758883` | 2 | +0.36 | +0.47 | −0.11 | |
| `way/97758869` | 1 | −0.09 | +0.02 | −0.11 | |
| `way/93784372` | 2 | −0.04 | −0.77 | +0.73 | Explained: another wall |
| `way/561751027` | 1 | 0.00 | +0.80 | −0.80 | Explained: a bank |
| `relation/4648943` | 1 | −1.18 | −0.14 | −1.05 | Explained: higher ground in front |
| `way/97318099` | 1 | −2.00 | −0.78 | −1.22 | Explained: a neighbour's roof |

- **`way/561751027`:** a bank ends 1 to 2 m in front of the wall and drops 3 m to its foot. The radar sees the top of the bank, at 399.2 m, and the line lies where that height puts it.
- **`way/93784372`:** the line belongs to a straight wall of 20 m inside the same outline, not to the wall of 10 m that was measured.
- **`way/97318099`:** the flat roof of `way/97318049`, 13 m in front, lies at 407.20 m and takes the part of the ground. The line lies where a corner at 407.0 to 407.8 m belongs. In an image without that building it moves to −0.80 m, against −0.78 m by height.
- **`relation/4648943`:** the wall stands in a cutting. The street in front of it lies at 398.5 to 400.2 m, but from 30 m on the ground is at 403.6 to 404.2 m. The beam comes from that higher ground and meets the wall above the cutting, so the line belongs to a corner at 403.4 to 404.0 m. If the middle leg may be only 20 m long, that line is gone and a weak one lies at the foot, at −0.10 to +0.22 m. From 40 m on it is back. A footbridge nearby plays no part: without it the image has the same line.

The base heights of both buildings in the scene, 402.34 m and 400.04 m, fit the ground around them.

Along the wall, the ends of `way/97758883`, `way/97758911`, `way/97758917` and `way/97758878` match the map within 0.1 m.

## Look: from `visual/1` to `visual/2`

All at 0.5 m with the same seeds. Grey values are medians with speckle.

| Variant | Lit asphalt | Open ground | Grass | Water | At the west wall of `way/97758883`: wall strip, then foot |
| --- | --- | --- | --- | --- | --- |
| Today | 53 | 72 | 80 | 40 | 249 to 255, then 255 |
| Asphalt *d* 0.05 instead of 0.02 | 64 | 72 | 80 | 40 | as today |
| Concrete *p* 0.2 instead of 1 | 53 | 72 | 80 | 40 | 224 to 241, then 255 |
| Concrete *p* 0 | 53 | 72 | 80 | 40 | 214 to 232, then 250 to 255 |
| Upper end of the display +5 dB | not measured | 61 | 68 | 34 | 214 to 228, then 236 to 240 |
| **Chosen, `visual/2`:** concrete *p* 0, asphalt *d* 0.035 | 59 | 72 | 80 | 40 | 214 to 232, then 250 to 255 |

- **Walls, concrete *p* 0:** the foot shows and nothing else changes. +5 dB shows it as well but darkens the whole image.
- **Streets, asphalt *d* 0.035:** the middle between shadow (43) and open ground (72). At 0.05 a street lost its edge against the ground.

- "Lit asphalt" is every street pixel that the asphalt value changes. The other street pixels, 60 %, have a median of 43: shadow, or something else lies over them.
- "Today" is `visual/1`, and its image equals the first picture bit for bit. The first four variants change one value of it each.
- The display change darkens the whole image. The two others change only their own surfaces.

## Time and memory

Three processes for each pixel size, three images of the same area in each. The map was sorted and the elevation unpacked before.

| Pixel | Image of the process | Loading | Imaging | Together |
| --- | --- | --- | --- | --- |
| 0.5 m | first | 16.7 to 19.4 s | 8.4 to 9.6 s | 25.2 to 29.0 s |
| 0.5 m | second and third | 2.8 to 3.5 s | 6.3 to 7.2 s | 9.1 to 10.5 s |
| 0.25 m | first | 15.7 to 18.6 s | 23.2 to 24.2 s | 38.9 to 42.7 s |
| 0.25 m | second and third | 2.7 to 4.3 s | 20.9 to 23.9 s | 24.3 to 27.8 s |

- **Loading** is all time inside the scene source. Of the first loading, 10 to 13 s fall into `ResolveAsync`, which asks for the heights. The sample first started its clock after that call, so the 13.3 s and 31.5 s it printed for the first images lack this part. Now it counts the whole request.
- **Loading sets the peak memory, not imaging.** The peak was 1,254 to 2,064 MB. In 14 of 18 images it did not grow by more than 6 MB after the scene was there; in the others by 65 to 160 MB.
- Sorting the map extract of 130 MB, once for each data folder, took 429 s.

## Adjoining squares

Measured on `1556dbd` at 0.5 m, `visual/2`, with speckle: the test block, its neighbour to the east and the one to the north. Every request had its own sources, so nothing was equal only because it was kept.

**With one series,** each square was compared with one image over both. Of 16 million pixel comparisons 7 differ, by 2e-7 of the value at most; 0.001 is allowed. The masks are equal.

**Without a series,** with the aircraft moved by 8 degrees between the requests:

| | East | North |
| --- | --- | --- |
| Building parts in both scenes | 629 | 1,075 |
| Without a partner of the same outline and roof shape | 0 | 0 |
| Trees and cars in the shared area, all at the same place and of the same size | 328 | 250 |
| Base height differs by: median, 99th percentile, greatest | 1.5, 22, 68 mm | 0.9, 11, 63 mm |
| Height above the base differs by more than 1 mm | 3 | 4 |

- **The base** follows the terrain grid of each scene, which page [53](50-radar-products-design/53-sar-area-and-neighbours.md) allows. The greatest difference is at `way/906873890`, where the ground steps by 2.9 m within 1 m.
- **The height above the base should be equal. This was a fault; it is corrected, see the next section.** It concerned `way/857533577` (363 mm), `way/181009946` (202 mm), `way/217685533` (20 mm), `way/93784331` (9 mm) and `way/371319722` (1.5 mm). Their roof height is estimated from the shorter side of the smallest enclosing rectangle, and each outline has two such rectangles of equal area. Rounding decided between them.

## The roof rule after the correction

Page [35](50-radar-products-design/35-height-and-terrain-rules.md) now says which of several equal rectangles counts. The same free requests again, on `7c4070d`:

| | East | North |
| --- | --- | --- |
| Building parts in both scenes | 631 | 1,080 |
| Height above the base differs by more than 1 mm | 0 | 0 |
| Greatest difference of that height | 0.18 mm | 0.98 mm |

- **The rule alone,** run by the library on the 1,711 pairs of outlines: no roof height differs by more than 1 mm and no direction by more than 0.2 degrees.
- **The margin of 0.0003:** between two frames the ratio of two areas moved by up to 0.000196. In a trial of several margins the first differences came back at 0.0005.
- **What it changed:** of 844 pitched roofs at most 31 got another estimated height, 25 lower and 6 higher, and at most 21 another direction, by up to 24 degrees. Roofs with a tagged height or direction are counted too, although the rule does not touch them. The greatest change is `way/857533577`, 363 mm lower.

## Where the heights come from

All 904 buildings and building parts with a corner in the test block:

| Height of the top | Number | Share |
| --- | --- | --- |
| Tagged | 2 | 0.2 % |
| From the number of levels | 265 | 29.3 % |
| Estimated | 637 | 70.5 % |

So shadows and wall strips in this image mostly show estimated heights. The shape of the roof is tagged on 172 of them.

## The museum at the harbour

In the first images `way/35929714` was missing, because only its small tower was drawn as a building part. Since the outline is drawn as well where parts cover less than 90 % of it, the museum has its roof, its west wall and its shadow, and the tower `way/738264366` stands out of it.

One wall of it stays dark, and that is right. The south-west wall of 20 m at rows 1075 to 1106 is in the scene and faces the radar. `way/208914624`, whose top lies at 418.9 m, stands 46 to 72 m in front of it. It shades 87 % of the wall, and from row 1080 to 1099 its whole height up to the roof at 407.0 m. The parallel wall north of it, at rows 1054 to 1075, is lit at 93 %.

## Bright wedges at the railway underpass

Where Eckenerstrasse passes under the railway, columns 781 to 889 and rows 591 to 681, the image has bright wedges on both sides of the tracks. This is a limit of the elevation data, not a fault.

- **What the rays meet:** 88 % of the first hits there are terrain steeper than 30 degrees. Its median grey value is 150, that of level ground at the height of the tracks 82.
- **Why it is steep:** the road lies at 397.5 to 398.8 m, the ground beside it at 403.4 to 403.8 m. DGM1 has a height every metre and no vertical walls, so the side of the cutting is a slope with up to 2.0 m of rise in 1 m. The side that faces the radar is bright. Whether a wall or a bank stands there is in neither the map nor DGM1.
- **The decks are there:** `way/28132755`, `way/115656844` and `way/119724926` have their tops at 403.4 to 404.1 m, the footbridge `way/640857478` at 403.0 to 403.6 m, all estimated. The ground under them is open, down to 398.8 m below the rails and 397.5 m below the footbridge.
- **The same at the pedestrian underpass** `way/16719838`: its ramps at columns 614 to 719 rise by up to 1.4 m in 1 m, with median grey values of 110 north of the tracks and 71 to 80 south of them. DGM1 is closed above the tunnel, so the ground runs across it.

## What the sampling leaves open

The test block at 0.5 m on `1556dbd`, `visual/2`, without speckle, made twice: as usual and with shifted rays. Only pixels above the noise floor in at least one of the two images count, 3.18 million of 4 million. Without a shift the two images are equal.

| Shifted by half their spacing | 99th percentile | 99.9th percentile | Greatest | Mask differs at |
| --- | --- | --- | --- | --- |
| Rays along the line | 0.124 dB | 0.25 dB | 1.48 dB | 0.0003 % |
| Rays and lines | 1.67 dB | 3.96 dB | 22.0 dB | 0.64 % |

The tolerance for the graphics-card version comes from the first row: 0.13 dB and 0.001 % (page [50](50-radar-products-design/50-sar-pipeline.md)). A card gets the same rays, so its lines do not move.

Over all pixels, those at the noise floor included, and without the pixels next to a change of the mask:

| Shifted by half their spacing | 99th percentile | 99.9th percentile | Greatest |
| --- | --- | --- | --- |
| Rays along the line | 0.110 dB | 0.24 dB | 0.81 dB |
| Rays and lines | 0.80 dB | 2.23 dB | 13.8 dB |

## A greatest height per line does not pay

Today one greatest height serves the whole image, and the first rays of every line reach as far as it demands. On the test block a height for each line would leave out 11.8 % of the first rays and 9.6 % of all rays, with the same pixels. Imaging took 5.40 s today and 5.13 s with it (medians of three rounds, ranges overlap). No margin at all would save 19.1 % of the first rays. It stays in slice L1.

## What `ResolveAsync` does in a first request

One process for each state, three requests in each:

| State | First | Second | Third |
| --- | --- | --- | --- |
| Code of `95d3e22` | 9.98 s | 1.32 s | 0.63 s |
| `1556dbd`, with the water index | 9.38 s | 1.30 s | 0.68 s |

One run each is not enough to call 0.6 s a gain. In the second state the first request spent 3.59 s on reading water from the map, 4.16 s on the first coverage check of the terrain and 0.97 s on the terrain grid. The first two belong to the height of the centre point, which is asked for before the area. It used 28 s of processor time.

### Why the first request is slow, and what is decided

Measured on `3a9c31b`, three processes for each row, medians in seconds. Place B lies 1.8 km from place A, on the same lake.

| Elevation tiles | First at A | Second at A | Third at A | First at B | Second at B |
| --- | --- | --- | --- | --- | --- |
| Without a cache folder, as in the sample then | 12.1 | 1.4 | 0.9 | 1.3 | 1.2 |
| With a filled cache folder, listed ahead | 6.7 | 1.9 | 2.1 | 1.7 | 1.1 |

Single runs vary much: the first request without a folder took 10.8 to 19.8 s, the later requests in both rows 0.8 to 2.3 s. The folder shows no gain for later requests.

- **Coverage check:** the check itself takes less than 0.1 s. The first one waits for the list of the tile folder, and an XYZ file must be read whole to know where it lies: 19 files, 526 MB. The sample gave `ElevationTileSource` no cache folder, so every start did this again. With the folder's index the list takes 0.04 to 0.06 s. It is made once for each source object.
- **Water from the map:** the height of a point on or near a lake depends on the lake's level, and the level on its whole shore. The lake reaches the 1.1 km around the place, so its whole box is read: 609 water tiles, 3.5 to 4.0 s to parse. They then stay in memory, 68 MB of the 256 MB kept. Every request reads the water four times, twice for the point and twice for the area; from memory that is 0.3 to 0.75 s together.

**Decided on 2026-12-23:**

1. The sample passes its cache folder to `ElevationTileSource`. No change in the library.
2. The [guide of the sample](../../../samples/Xpleria.Xraypro.Sar.Demo/README.md) has a section for programs that stay running: cache folders for both sources, `PrepareAsync` of both, then one area resolved at each place of interest before the first user comes.
3. No new cache in the library.

**Rejected:** keeping the water between the point and the area. It would save at most half of the 0.3 to 0.75 s and needs a further cache with its own rules. Reading less water for the point only moves the cost, because the area and the scene need the same lake.

**Not measured:** a folder with thousands of tiles. The coverage check looks through all files for each of up to 4,096 places, and the cache takes 3.8 MB for each DGM1 tile. A request by direction and range was not measured either.
