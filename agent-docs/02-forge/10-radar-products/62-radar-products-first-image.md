# First real image: positions, time and look

classification: [ATTN-PUBLIC]

- **Scope:** Does the first image of a real place show things where the map has them, how long does it take, and which brightness values change after it?
- **Keywords:** S8, M2, first image, test block, position, wall foot, double reflection, eleven walls, look, time, memory
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** images made with the sample [Xpleria.Xraypro.Sar.Demo](../../../samples/Xpleria.Xraypro.Sar.Demo/README.md) at `e0535e1`; own measurements

## Result so far

- **Position: seven of eleven walls lie within 0.11 m of where they belong.** Two of the other four are explained by the place itself. Two are open, and M2 waits for them.
- **Direction and sides are right:** north is up, nothing is mirrored, and shadows fall away from the radar.
- **Look and time:** in work.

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
| `relation/4648943` | 1 | −1.18 | −0.14 | −1.05 | **Open** |
| `way/97318099` | 1 | −2.00 | −0.78 | −1.22 | **Open** |

- **`way/561751027`:** a bank ends 1 to 2 m in front of the wall and drops 3 m to its foot. The radar sees the top of the bank, at 399.2 m, and the line lies where that height puts it.
- **`way/93784372`:** the line belongs to a straight wall of 20 m inside the same outline, not to the wall of 10 m that was measured.
- **The two open ones:** the line is sharp, but lies where a corner about 4 m above the ground would be. A neighbour's flat roof in front of the wall could take the part of the ground. A wrong base height or a fault in the double reflection would look alike, so this needs a proof: the heights in the scene, and an image without the neighbour.

Along the wall, the ends of `way/97758883`, `way/97758911`, `way/97758917` and `way/97758878` match the map within 0.1 m.

## Time and memory

One run each, with loading:

| Pixel | Time | Peak memory of the process |
| --- | --- | --- |
| 0.5 m, nothing of the scene in the cache | 13.3 s | 1,547 MB |
| 0.25 m | 31.5 s | 1,500 MB |

Sorting the map extract of 130 MB, once for each data folder, took 429 s. Loading and imaging are still to be measured apart.
