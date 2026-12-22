# SAR image formation

classification: [ATTN-PUBLIC]

- **Scope:** Where does a hit land in the image, how bright is it, and how do resolution, speckle and display work?
- **Keywords:** ground range, slant range, reference height, orientation, brightness profile, energy, double bounce, resolution cell, speckle, looks, noise floor, decibel, PNG
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [note 42](../42-radar-products-sar-geometry.md), for geometry, speckle and display formulas; papers linked in place, read 2026-12-22 as abstracts and quoted parts; arithmetic on this page

Proposed. The readings of slant range (distance to the swath's centre) and swath width (on the ground) are decided.

**Brightness is synthetic.** Note 42 found no reflection values that hold for a material as such; published figures belong to one scene, band and angle. The library therefore uses an invented, versioned profile and claims no calibration, in the documentation and in `ProductInfo`.

## Position in the image

### Reference height

A distance alone does not say where on the ground something lies. The conversion needs a reference height *z₀*:

- **From a point or a polygon:** the ground height at the centre. A mean over the area was rejected, because it would tie the position of a pixel to the size of the area.
- **In a series of images:** the value of the first image.
- **From slant range and swath width:** the ground height at the centre of the swath. That centre depends on the height, so `ResolveAsync` starts with the height below the radar, computes the centre, reads the height there and repeats until it changes by less than 1 m, at most 5 times. If it does not settle, the last value is used with a notice.
- An error of 1 m in *z₀* moves a point by 0.30 m in the example of [80-testing.md](80-testing.md).

`ImageGrid` and the product's metadata state *z₀* and its datum. `ToSarArea` in `Core` calculates with one given ground height; the repetition is done by `ResolveAsync`, which has the terrain.

From the slant range to the distance on the ground the Earth's curvature counts. At a slant range of 50 km and a height of 8 km, the flat formula is 31 m too long. `ResolveAsync` therefore calculates on the ellipsoid. Inside the image, the plane that touches the Earth at the area's centre is used; at the edge of a 5 km image it is 0.5 m above the Earth's surface.

### Ground or slant range

With *R* the distance of a hit to the radar position of its line and *H* the radar's height above the reference plane:

| `RangeProjection` | Column coordinate | Use |
| --- | --- | --- |
| `Ground` (default) | √(R² − (H − z₀)²) | Equal metres on the ground. The image can be laid on a map by its four corners |
| `Slant` | R | What the radar measures; for comparison and tests |

Ground range is still a radar image, not a map. A roof is nearer to the radar than the ground below it and so appears shifted towards the radar in both. Points above *z₀* are not corrected.

### Orientation

- Columns run from near to far.
- Rows run in the direction 90 degrees clockwise from the viewing direction, seen from above. Shown in the usual way, with row 0 at the top, the image is then a turned map and never a mirrored one.
- Note 42 suggests rows in order of time. That mirrors the image when the radar looks to the right, so it is not used; `ImageGrid` states in which direction time runs instead.
- `ImageGrid` also gives the four corners and the viewing direction. This is the default orientation. The request can turn the picture's rectangle on the ground, for example along a road or with north at the top (see [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md)).
- Pixel *j* of *N* covers the range from *start + j · spacing* to *start + (j + 1) · spacing*; its centre is at *j + 0.5*.

## Brightness

### Energy of an interval

The unit is the lit interval between two neighbouring rays (see [50-sar-pipeline.md](50-sar-pipeline.md)). Seen from the radar, it has the area

> A = line distance x range x angle between the two rays

and it lies on a surface with the angle of incidence *i*. The surface behind it has the area *A / cos i*. The interval adds to the image

> E = s(class, i) · (A / cos i) / (ground area of one pixel)

spread evenly over the pixels between its two ranges.

- **Brightness does not depend on the number of rays.** Splitting an interval splits its area, and the sum stays the same. Flat open ground of one class gives exactly *s(class, i)*, whatever the ray spacing. A trial calculation with 1, 2 and 64 intervals per pixel agrees to 14 digits.
- Layover and slopes facing the radar become brighter by themselves, because more surface falls into one pixel.
- The loss of power with distance is left out, as a real processor corrects it.

### Profile `visual/1`

> s(class, i) = d · cos² i + p · cos^m (i)

A diffuse part, and a mirror-like part that only shows when the surface faces the radar. The square keeps *s / cos i* finite at grazing angles. This follows the Phong-type shading that the comparison by [Balz, Hammer and Auer](https://elib.dlr.de/94312/1/Balz_Hammer_Auer_2015.pdf) describes for existing simulators.

| Class | d | p | m | q (double bounce) |
| --- | --- | --- | --- | --- |
| Calm water | 0.001 | 2 | 400 | 0.8 |
| Asphalt | 0.02 | 0.5 | 100 | 0.7 |
| Concrete, paving, walls | 0.15 | 1 | 40 | 0.8 |
| Roof | 0.2 | 1 | 40 | 0.6 |
| Metal (vehicles, masts) | 0.3 | 5 | 60 | 0.9 |
| Soil, unknown ground | 0.08 | 0.1 | 10 | 0.3 |
| Grass, low vegetation | 0.12 | 0 | - | 0.1 |
| Trees | 0.25 | 0 | - | 0 |

These are start values chosen for order only: water darkest, then roads, open ground, vegetation, buildings. The slice with the first real image adjusts them by eye; a change makes `visual/2`. An application can pass its own `IBrightnessProfile`.

**Trees** are a crown and a trunk of a few triangles and let nothing through in the first version. Real crowns are partly transparent, so tree shadows come out too dark. A pass-through share per crown is the later step; it needs more than one hit per ray.

### Double reflection between wall and ground

The bright lines at the foot of walls make a city image look like one. After a first hit the ray is mirrored, and if it meets a second surface, the path from there back to the radar is checked for obstacles.

- **Range:** half the whole path, *(d₁ + d₂ + d₃) / 2*. **Line:** the middle between the two hits along the path. Both follow the published method of RaySAR ([Auer et al. 2009](https://elib.dlr.de/63055/1/Auer_Zhu_Hinz_Bamler_CMRT09.pdf)).
- **Brightness:** *q₁ · q₂ · (A / ground area of one pixel) · cos^60 δ*, where *δ* is the angle between the direction after the second reflection and the direction back to the radar. A wall square to the beam lights up; one turned by some degrees fades.
- **Counted once.** The same path can be found from the wall and from the ground. Only the one that starts at the steeper surface counts, the one whose normal is closer to horizontal. If both are equally steep, the one with the lower primitive number counts. The return over the other way round is part of *q*.
- Three and more reflections are left out. The greatest length of the middle leg is an option (start value 100 m).

For a wall square to the beam, every height on the wall leads to nearly the same range, that of the wall's foot. In note 42's example (radar 100 m high, wall at 100 m) the foot gives 141.421 m and a hit 10 m up gives 141.640 m. At 3,000 m height and 10 km distance the difference for 20 m up the wall is 0.018 m, far below a pixel. So the line is sharp, as in real images.

### Sums that do not depend on threads

Floating-point sums change with the order of additions, so threads would make the image vary from run to run. **Pixels therefore accumulate in 64-bit integers**, scaled by 2^32. Integer addition gives the same sum in any order. That leaves room for about 93 dB above a pixel value of 1 and 96 dB below it; the profile's values and the smallest intervals after 6 halvings lie well inside.

Direct returns and double reflections go to two separate sums if `SarOptions.KeepLayers` is set, for tests and explanations. Normally there is one.

## Resolution, noise and speckle

Pixel spacing and resolution are two things. Pixels are the grid of the image; the resolution cell is the smallest thing the radar separates, and **speckle belongs to the cell**. Raney and Wessels make the same point and base speckle simulation on it ([1988](https://doi.org/10.1109/36.7693)). Independent noise per pixel was rejected for that reason; it looks like television snow.

Per look and pixel, with *I* the sum from above and *N₀* the noise floor:

1. Take a random complex number with independent normal parts and mean power 1. Its counter is row, column and look, with rows and columns counted from the grid's anchor. So blocks and threads do not matter, and in a series the pattern continues from one image to the next. The filter reads a few pixels beyond the image's edge.
2. Multiply by √(I + N₀).
3. Filter with a bell curve *h* along rows and columns, whose squares add up to 1 and whose *h²* has the resolution as its width at half height.
4. Take the squared magnitude, and average over the looks.

One step thus gives resolution, speckle and noise together. The mean of the result is the sum *I + N₀*, blurred to the resolution.

- **Statistics:** on an even area the relative spread is *1 / √L* for *L* looks, as in note 42. Neighbouring pixels correlate with *2^(−2/r²)*, *r* being resolution over pixel spacing. A trial with 160,000 pixels, value 0.2 and 4 looks gave a mean of 0.199 and a spread of 0.501 (expected 0.2 and 0.5), and a correlation of 0.536 (expected 0.540) at *r* = 1.5.
- **Defaults:** resolution 1.5 times the pixel spacing, 4 looks, noise floor −25 dB. A resolution finer than the pixel spacing is refused, because the grid could not show it.
- Speckle and noise can be turned off. The geometry tests use that.
- Speckle also breaks up bright lines from double reflections, which a real strong reflector would not show to that degree. Accepted for the first version.

## Values and display

| Layer | Type | Meaning |
| --- | --- | --- |
| Intensity | `float`, linear | The result of the steps above. Not calibrated |
| Mask | 1 byte | Inside the polygon, outside it, or shadow (no lit interval) |
| Display | 8 or 16-bit grey | Made from the intensity on output |

Display value: *D = 10 · log₁₀(I)*, then linear from *D_low* to *D_high* onto the grey range and cut off at both ends. The default, −30 to 0 dB, is **fixed**, so two images compare directly and rows can be written before the image is complete. Example from note 42: −20 dB gives the 8-bit value 85. An automatic scale would need the whole image first; if wanted, it comes from a coarse preview.

The mask keeps "outside" apart from "dark". Outside pixels are transparent or black in the PNG, by option.

## Output files

| Output | First version |
| --- | --- |
| PNG, 8 or 16 bit, with credits in its text fields | yes |
| `ProductInfo` and `ImageGrid` as JSON | yes |
| Raw 32-bit intensity rows through `ISarImageSink` | yes |
| GeoTIFF | Later, as an optional writer. A viewer would lay the picture over a map as if every pixel were in its true place, but roofs and moving vehicles are not. It needs a consumer who knows that, and a rotated map grid that many viewers handle poorly |
| Exchange formats for SAR data | No. Nobody has asked for one, and a synthetic image must not look like a product of a real sensor |

## Known limits, to be stated in the guide

- Brightness is invented; only the geometry is meant to be right.
- Moving vehicles are missing until step 5 of the plan is built. Afterwards they appear displaced and smeared, as in a real image.
- No partly transparent trees, no more than two reflections.
- Straight, level flight at right angles to the view.
- Nearly all building heights at the test place are estimates, and so are bridge heights.
