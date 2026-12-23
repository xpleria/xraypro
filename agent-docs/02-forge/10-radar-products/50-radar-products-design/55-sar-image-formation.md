# SAR image formation

classification: [ATTN-PUBLIC]

- **Scope:** Where does a hit land in the image, how bright is it, and how do resolution, speckle and display work?
- **Keywords:** ground range, slant range, reference height, orientation, brightness profile, energy, double bounce, resolution cell, speckle, looks, noise floor, decibel, PNG
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [note 42](../42-radar-products-sar-geometry.md), for geometry, speckle and display formulas; papers linked in place, read 2026-12-22 as abstracts and quoted parts; arithmetic on this page

Approved on 2026-12-22. Slant range is the distance to the swath's centre; swath width is measured on the ground.

**Brightness is synthetic.** Note 42 found no reflection values that hold for a material as such; published figures belong to one scene, band and angle. The library therefore uses an invented, versioned profile and claims no calibration, in the documentation and in `ProductInfo`.

## Position in the image

### Reference height

A distance alone does not say where on the ground something lies. The conversion needs a reference height *z₀*:

- **From a point or a polygon:** the ground height at the centre. A mean over the area was rejected, because it would tie the position of a pixel to the size of the area.
- **In a series of images:** the value of the first image.
- **From slant range and swath width:** the ground height at the centre of the swath. How that is found is described below.
- An error of 1 m in *z₀* moves a point by 0.30 m in the example of [80-testing.md](80-testing.md).

`ImageGrid` and the product's metadata state *z₀* and its datum.

### From a slant range to a place

Looking for: the point on the ground in the centre direction whose distance from the radar is *R*. Repeating "read the height, calculate the place" can swing between two places for ever, so the place is **enclosed** instead:

1. Start with the whole stretch from the point below the radar to the distance at which ground as high as the radar is *R* away. From the lowest and highest ground on it (`GetHeightExtentAsync`) follow two distances on the ground, which give a shorter stretch. Repeat as for the margins in [50-sar-pipeline.md](50-sar-pipeline.md): the stretch shrinks and never grows, so no solution is lost. At the nearer one the ground is at most *R* away, at the farther one at least *R*. So a solution lies between them.
2. Walk from the nearer to the farther in steps of the terrain's own spacing, and note where the distance passes *R*. Halve that step until the remaining error is below 0.01 m or the step is below 1 mm. At a jump in the terrain only the second end is ever reached.
3. **Several solutions** are possible on slopes that face the radar steeply. All of them have the same slant range, so the one with the **smallest distance on the ground** counts, and the notice `sar.range-ambiguous` gives the number. Limit: two solutions within one step of the walk are not seen, nor is one within a step of ground without data. The step is a thousandth of the stretch and at least 1 m, because the strip is loaded as an area; so bounds that are too wide make it coarser. Above 10 m (start value) the notice `sar.range-coarse` gives the step.
4. If the remaining error is above 0.1 m (a step or a gap in the terrain), or the ground there has no data, the request is refused with the distance that was reached.

`ToSarArea` in `Core` calculates with one given ground height and has no such search; `ResolveAsync` has the terrain and does it.

### Ground range on the curved Earth

*R* is the distance of a hit to the radar position of its line, *H* the radar's height and *z₀* the reference height, **both above the same vertical datum**.

**One definition holds everywhere:** a hit appears where the reference surface has the same line and the same distance. The reference surface is the Earth's surface raised to *z₀*. It is curved, and the place is calculated in the vertical plane of the line. With *y* the distance on the ground from the point below the radar and *ρ* the radius of the Earth there:

> sin²(y / 2(ρ + z₀)) = (R² − (H − z₀)²) / (4 (ρ + H)(ρ + z₀))

For a flat scene built by hand, *ρ* is infinite and this becomes *y = √(R² − (H − z₀)²)*, the formula of the known answers.

- That is for the line through the anchor. Lines beside it cut the Earth's surface lower by *t² / 2ρ* at a distance *t*, which `ImageGrid` includes.
- The pixel grid lies on the plane that touches the Earth at the anchor: north and east in metres. Seen from above it differs from distances on the ground by 3 millionths at 14 km, 4 cm.
- **A flat reference plane was the first proposal and is dropped.** At 14 km from the anchor it lies 15 m above the Earth's surface, which would shift the image by several metres and make it inexact on a map. A trial calculation with the curved surface returns points at the anchor, 10 km along, 10 km across and 13.5 km diagonally to their place without a measurable error.

| `RangeProjection` | Column coordinate | Use |
| --- | --- | --- |
| `Ground` (default) | *y* as above, across the anchor's plane | Equal metres on the ground. The image can be laid on a map by its four corners |
| `Slant` | R | What the radar measures; for comparison and tests |

Ground range is still a radar image, not a map. A roof is nearer to the radar than the ground below it and so appears shifted towards the radar in both. Points above *z₀* are not corrected.

**Hits nearer than the reference surface.** A high roof can be nearer to the radar than any point of the reference surface. Example: radar 1,000 m high, a roof 20 m high at 10 degrees from the vertical, is 995.74 m away, less than 1,000 m, and the formula has no solution. Such an echo would arrive before that of the ground directly below the aircraft. It lies before the near edge of any permitted area, so it is outside the image: the hit is left out, and an interval that reaches over the limit counts only up to it. The ground hidden by the roof stays dark.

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

spread evenly over the columns between its two ranges. Each pixel gets the share that the interval **overlaps** it, so an interval that ends inside a pixel counts there in part. An interval of width 0, such as a wall that lies at one range, goes wholly into the pixel that contains it.

"Ground area of one pixel" is its area on the reference surface: spacing times spacing for a ground-range image, and *line spacing x range spacing x dy/dR* for a slant-range image, which on flat ground is *R / y* times larger.

- **Brightness does not depend on the number of rays.** Splitting an interval splits its area, and the sum stays the same. Flat open ground of one class gives exactly *s(class, i)*, whatever the ray spacing. A trial calculation with 1, 2 and 64 intervals per pixel agrees to 14 digits.
- Layover and slopes facing the radar become brighter by themselves, because more surface falls into one pixel.
- The loss of power with distance is left out, as a real processor corrects it.

### Profile `visual/2`

> s(class, i) = d · cos² i + p · cos^m (i)

A diffuse part, and a mirror-like part that only shows when the surface faces the radar. The square keeps *s / cos i* finite at grazing angles. This follows the Phong-type shading that the comparison by [Balz, Hammer and Auer](https://elib.dlr.de/94312/1/Balz_Hammer_Auer_2015.pdf) describes for existing simulators.

| Class | d | p | m | q (double bounce) |
| --- | --- | --- | --- | --- |
| Calm water | 0.001 | 2 | 400 | 0.8 |
| Asphalt | 0.035 | 0.5 | 100 | 0.7 |
| Concrete, paving, walls | 0.15 | 0 | - | 0.8 |
| Roof | 0.2 | 1 | 40 | 0.6 |
| Metal (vehicles, masts) | 0.3 | 5 | 60 | 0.9 |
| Soil, unknown ground | 0.08 | 0.1 | 10 | 0.3 |
| Grass, low vegetation (`Vegetation`) | 0.12 | 0 | - | 0.1 |
| Trees (`Tree`) | 0.25 | 0 | - | 0 |

The values are chosen for order only: water darkest, then roads, open ground, vegetation, buildings. The first real image changed two of them by eye, which made `visual/2` ([page 62](../62-radar-products-first-image.md)):

- **Asphalt *d* was 0.02.** Seen flat, such a street lies below the noise floor and looks like shadow.
- **Concrete *p* was 1 with *m* 40.** Walls that face the radar were white all over, and the line of the double reflection at their foot did not show. Paving loses its bright facing part too, which only a steep view would show.

Any further change makes `visual/3`. An application can pass its own `IBrightnessProfile`. Its value of *s / cos i* must stay between 0 and 1,000 and *q* between 0 and 1; this is checked over all angles in steps of 0.1 degrees when the imager is created, and values are cut off there while tracing.

**Trees** are a crown and a trunk of a few triangles and let nothing through in the first version. Real crowns are partly transparent, so tree shadows come out too dark. A pass-through share per crown is the later step; it needs more than one hit per ray.

### Double reflection between wall and ground

The bright lines at the foot of walls make a city image look like one. After a first hit the ray is mirrored, and if it meets a second surface, the path from there back to the radar is checked for obstacles.

- **Range:** half the whole path, *(d₁ + d₂ + d₃) / 2*. **Line:** the middle between the two hits along the path, which is an approximation. Both follow the published method of RaySAR ([Auer et al. 2009](https://elib.dlr.de/63055/1/Auer_Zhu_Hinz_Bamler_CMRT09.pdf)).
- **Brightness:** *q₁ · q₂ · (A / ground area of one pixel) · max(0, cos δ)^60*, where *δ* is the angle between the direction after the second reflection and the direction back to the radar. A wall square to the beam lights up; one turned by some degrees fades. From 90 degrees on the value is 0: without the limit, the even exponent would count an echo that leaves in the opposite direction in full.
- **Counted once.** The same path can be found from the wall and from the ground, because both ends must be visible from the radar. Only the one that starts at the steeper surface counts, the one whose normal is closer to horizontal. If both are equally steep, the static scene counts before a vehicle, then the lower primitive number. The return over the other way round is part of *q*.
- **A second surface that faces away from the radar gives no echo,** and no return ray is traced.
- **An echo counts only if it lands no farther away than where its first ray would pass the height of the second surface.** Images trace only rays that reach low ground at their near edge or behind it. Without this rule an image that begins a little farther away would lack an echo that its neighbour shows. Vertical walls always keep to it. What is lost are paths over a steep bank or facade that leans back and sends the beam level or upwards to another slope. Found in slice S5 with a test that failed before.
- **Weaker than a thousandth** (*δ* above 27 degrees) an echo is left out, and first surfaces tilted by less than 30 degrees are not followed: together with a second one they cannot turn the beam back. The smallest tilt found in a search over random pairs was 38.8 degrees.
- Three and more reflections are left out. The greatest length of the middle leg is an option (start value 100 m).

For a wall square to the beam, every height on the wall leads to nearly the same range, that of the wall's foot. In note 42's example (radar 100 m high, wall at 100 m) the foot gives 141.421 m and a hit 10 m up gives 141.640 m. At 3,000 m height and 10 km distance the difference for 20 m up the wall is 0.018 m, far below a pixel. So the line is sharp, as in real images.

### Sums that do not depend on threads

Floating-point sums change with the order of additions, so threads would make the image vary from run to run. **Pixels therefore accumulate in 64-bit integers**, scaled by 2^32. Integer addition gives the same sum in any order. That leaves room for about 93 dB above a pixel value of 1 and 96 dB below it; the profile's values and the smallest intervals after 6 halvings lie well inside. The greatest possible sum is that of a surface 5 km deep facing the radar at 1,000 times the brightness of 1, all in one column of 0.25 m: 2 x 10⁷, a hundredth of the limit. Rounding to the scale's smallest unit is 96 dB below 1 and far below the noise floor.

Direct returns and double reflections go to one sum. **Whoever needs them apart makes two images:** one with `SarOptions.MaxReflectionMetres = 0`, which is the direct part, and one as usual. The second minus the first is the reflected part. Two conditions:

- **Speckle off, and everything else in the request and the options the same.** `MaxReflectionMetres` also widens the area that is loaded. The size of the picture and the direct part do not depend on that; a test compares both images where no wall can reflect.
- **Subtract linear power only,** the values of `SarImage.Intensity`. The difference of decibels or of grey values in a PNG file means nothing.

An option `KeepLayers` with two sums was planned and left out: it would double sums, filter, sink and memory for something that two requests give already. The price is the time of a second image.

## Resolution, noise and speckle

Pixel spacing and resolution are two things. Pixels are the grid of the image; the resolution cell is the smallest thing the radar separates, and **speckle belongs to the cell**. Raney and Wessels make the same point and base speckle simulation on it ([1988](https://doi.org/10.1109/36.7693)). Independent noise per pixel was rejected for that reason; it looks like television snow.

Per look and pixel, with *I* the sum from above and *N₀* the noise floor:

1. Take a random complex number with independent normal parts and mean power 1. Its counter is row, column and look, with rows and columns counted from the grid's anchor. So blocks and threads do not matter, and in a series the pattern continues from one image to the next. The filter reads a few pixels beyond the image's edge.
2. Multiply by √(I + N₀).
3. Filter along rows and columns with the weights *h(k) = 2^(−2k²/r²)* for whole *k* from −⌈2r⌉ to ⌈2r⌉, *r* being resolution over pixel spacing, scaled so that their squares add up to 1. So *h²* has the resolution as its width at half height. At *r* = 1.5 that is 7 weights.
4. Take the squared magnitude, and average over the looks.

One step thus gives resolution, speckle and noise together. The mean of the result is the sum *I + N₀*, blurred to the resolution.

- **Statistics:** on an even area the relative spread is *1 / √L* for *L* looks, as in note 42. Neighbouring pixels correlate with *(Σ h(k) · h(k+1))²*: 0.199 at *r* = 1, 0.539 at 1.5 and 0.707 at 2. The tests use this sum, not the formula *2^(−2/r²)* for a continuous curve, which gives 0.25 at *r* = 1. A trial with 160,000 pixels, value 0.2 and 4 looks gave a mean of 0.199 and a spread of 0.501 (expected 0.2 and 0.5), and a correlation of 0.536 (expected 0.539) at *r* = 1.5.
- **Defaults:** resolution 1.5 times the pixel spacing, 4 looks, noise floor −25 dB. A resolution finer than the pixel spacing is refused, because the grid could not show it. The coarsest is 16 pixels, because the filter's border and time grow with it.
- **The image is traced with a border of ⌈2r⌉ pixels on every side**, 3 at the default, so the filter never lacks neighbours. If that border reaches the point below the radar or the horizon, the image is refused.
- **Lit, shadow and outside are not filtered.** They say what was traced at the pixel, whatever the resolution.
- Speckle and noise can be turned off. The geometry tests use that. Without speckle the filter uses the weights *h²* on the mean, which gives the same mean image, and a resolution of 0 leaves it out.
- Speckle also breaks up bright lines from double reflections, which a real strong reflector would not show to that degree. Accepted for the first version.

## Values and display

| Layer | Type | Meaning |
| --- | --- | --- |
| Intensity | `float`, linear | The result of the steps above. Not calibrated |
| Mask | 1 byte | Inside the polygon, outside it, or shadow (no lit interval) |
| Display | 8 or 16-bit grey | Made from the intensity on output |

Display value: *D = 10 · log₁₀(I)*, then linear from *D_low* to *D_high* onto the grey range and cut off at both ends. The default, −30 to 0 dB, is **fixed**, so two images compare directly and rows can be written before the image is complete. Example from note 42: −20 dB gives the 8-bit value 85. An automatic scale would need the whole image first; if wanted, it comes from a coarse preview.

The mask keeps "outside" apart from "dark". Outside pixels are transparent or black in the PNG, by option (`PngOptions.TransparentOutside`). A grey PNG can only mark one grey value as transparent, so with transparency 0 is kept for outside pixels and the darkest pixel inside is 1.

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
- Things narrower than half a pixel along the flight path can be missed (see [50-sar-pipeline.md](50-sar-pipeline.md)).
- Moving vehicles are missing until step 5 of the plan is built. Afterwards they appear displaced and smeared, as in a real image.
- No partly transparent trees, no more than two reflections.
- Straight, level flight at right angles to the view.
- Nearly all building heights at the test place are estimates, and so are bridge heights.
