# Weather, MTI and PPI

classification: [ATTN-PUBLIC]

- **Scope:** How do weather, MTI and PPI sample a sector, and what do they return?
- **Keywords:** weather, MTI, GMTI, PPI, plots, tracks, tracker, spokes, beam width, blocks, visibility, horizon, sector
- **Status:** forge: active
- **Updated:** 2026-12-23
- **Sources:** [requirements](../../../../docs/02-requirements.md); [20-shared-types.md](20-shared-types.md); [40-simulation.md](40-simulation.md); [note 43](../43-radar-products-radar-formats.md)

Approved on 2026-12-22.

## Common shape

Each product is one class with one method. The request names the radar (an aircraft identity, or a `PlatformState` for use without `World`), a `Scan` and an optional time. A `Scan` is a sector and the width of a single beam (see [20-shared-types.md](20-shared-types.md)). The result is complete and immutable, and carries a `ProductInfo`.

**From sector to spokes** (weather and PPI):

- Number of spokes: sector angle divided by beam width, rounded up. Their centres divide the sector evenly, and each spoke reports the beam width as its opening. If the division leaves a remainder, the spacing is smaller than the beam width and neighbouring spokes overlap a little. Example: 40 degrees with a beam of 3 degrees give 14 spokes, 2.86 degrees apart.
- A beam wider than the sector gives one spoke with the full beam width.
- Weather: if the sector's elevation opening is larger than the beam, the same rule gives several rows of spokes, one above the other. That is how a volume of weather is scanned.
- Order: rows from low to high, in each row clockwise.
- Limits per request (start values, options): 3,600 spokes, and 10 million blocks in total, which are up to 30 MB with their states. Both are checked before any memory is taken. Spokes alone would not limit a request with very short blocks.
- **A block with some invalid samples** (weather): if at least half of its samples are valid, it is valid and its value is the mean of those. Otherwise it takes the more frequent invalid state; if equal, `OutsideCoverage`. PPI applies the same rule to the share of the block's **area** instead of the number of samples, because its walks take steps of different length.

These results are small. A full circle of 360 spokes with 1,000 blocks of 2 bytes takes about 0.7 MB. So they are returned whole, and only SAR images are streamed.

## Weather

```csharp
public sealed class WeatherRadar {
    public WeatherRadar(IWeatherField field, IPlatformSource? platforms = null);
    public ValueTask<SpokeSet> ScanAsync(WeatherRequest request, CancellationToken ct = default);
}

public interface IWeatherField {
    ulong? Seed { get; }
    float IntensityAt(in GeoPosition position, DateTimeOffset time);   // 0..1; NaN: not known
}
```

**The built-in field** is a function of seed, position and time, like the rest of the world. It adds two parts and cuts the sum off at 1. All numbers are start values, invented for a plausible picture.

| Part | Shape | Life |
| --- | --- | --- |
| Storm cells | Bell-shaped, 3 to 10 km wide, top at 6 to 12 km, peak 0.4 to 1.0 | Born in cells of 40 km and 30 minutes, 0 to 3 each; grow and decay smoothly within 60 minutes |
| Rain areas | Smooth noise with a scale of 60 km, only its upper part counts; top at 4 km, peak 0.4 | Changes over 3 hours |

- Both drift with one wind per seed. A storm cell is found by looking back along the wind for at most its lifetime, so only a few birth cells need checking.
- A spoke is a cone from the radar. Each block averages 3 points across, 3 in height and 2 along the block (start values), so a wide beam blurs small cells, as a real one does.
- **Value:** intensity 0 to 1 becomes 0 to 1023, rounded. 0 means none. **It is the library's own synthetic scale**, neither a rain rate (mm/h) nor an echo strength (dBZ). Either would claim a calibration that does not exist; an application may define its own table.
- **Validity** is separate from the value. `NotObserved`: the block lies below the Earth's surface, or the field returns no number there. `OutsideCoverage`: beyond the aircraft's region.
- `IWeatherField` lives in `Weather`. An application can supply its own field, for example from recorded weather.
- Terrain does not block weather beams, and rain does not weaken the beam behind it, in the first version.

**As built:**

- `WeatherRequest` holds the aircraft's identity or the radar's state, an optional time, the `Scan` and an optional block length; without one, 250 m is used (a start value) and `input.defaulted` says so.
- A spoke has as many blocks as reach the farthest range, so the last block may end beyond it.
- Samples are spread evenly over the beam's opening in both directions and travel on straight lines; "below the surface" means a height below 0.
- A block takes the invalid state that more of its samples have. A sample outside the region counts as outside, whatever its height.
- The wind of a seed is 5 to 15 m/s. A storm cell lives 30 to 60 minutes. All of these are invented.
- The field is called from several threads, one spoke each.

## MTI

```csharp
public sealed class MtiRadar {
    public MtiRadar(ITargetSource targets, IPlatformSource? platforms = null,
                    ISceneSource? terrain = null, MtiOptions? options = null);
    public ValueTask<MtiScan> ScanAsync(MtiRequest request, CancellationToken ct = default);
}

public sealed record MtiScan : IRadarProduct {
    public required TargetType Type { get; init; }
    public required IReadOnlyList<Plot> Plots { get; init; }
    public required IReadOnlyList<Track> Tracks { get; init; }
    public required ProductInfo Info { get; init; }
}
```

- The request holds a single `TargetType` (in `Core`), not a set, so a mixed scan cannot be expressed. The value 0 is refused.
- **Order of work:** targets of this type in the sector, then range and region limits, visibility, speed along the line of sight against the mode's minimum, a random detection decision, and measurement errors.
- **The smallest speed counts both ways:** a target is dropped if the *amount* of its speed along the line of sight is below the minimum, whether it approaches or recedes. It is the target's own speed over ground; the radar's motion is taken out first.
- **A target without a plot can still have a track.** Simulation tracks need only sector, region and visibility, because they come from the simulation and not from detection. So a vehicle crossing the line of sight has a track and no plot.
- **A target that stands** has no course over ground. Its simulation track carries the heading of its state as course.
- The random draws depend on measurement seed, radar, time and target. The same request gives the same plots; the next scan gives new errors.
- A scan is a snapshot: all plots carry the time of the request. The turning of an antenna is not simulated.

| `Plot`, a measurement | `Track`, a state over time |
| --- | --- |
| Time | Number, stable while the target exists; time |
| Slant range, azimuth, elevation angle | Position |
| Speed along the line of sight, positive when approaching | Speed over ground, course, climb rate |
| Position calculated from the measurement | Type |
| Standard errors of range and azimuth | Origin: `Simulation` or `Tracker` |

Plots have no link to the true target; a separate debugging option exposes it. Neither plots nor tracks contain a map identity, road name or route (see [30-data-sources.md](30-data-sources.md)). A plot is a measurement with a time, a track is a state with a time; neither is a decorated form of the other. Tracks from the simulation are exact, and `Origin` marks them as such.

**Profiles per type.** All values are **synthetic defaults**, chosen for plausible results. The performance figures in note 43 belong to particular sensors and test conditions, so they serve as references and are not copied. The profile's name and version go into the product.

| `mti/1` | Air | Ground | Maritime |
| --- | --- | --- | --- |
| Detection probability | 0.9 | 0.9 | 0.9 |
| Range error (standard deviation) | 50 m | 10 m | 30 m |
| Azimuth error (standard deviation) | 0.1 x beam width | 0.1 x beam width | 0.1 x beam width |
| Smallest speed along the line of sight, either way | 20 m/s | 2 m/s | 1 m/s |

The beam width supplied by the caller thus sets how well a target is located across the beam. False alarms are an option and off by default.

**Visibility** uses the terrain when a scene source is configured (not an elevation source: its grid lies in the source's own system, which only `Geo` can convert, while `GetTerrainAsync` gives terrain in a local frame, with credits and origin), with the usual enlarged Earth radius (4/3) for refraction. Without one, only the horizon of a smooth Earth hides targets, and a notice says so. A surface model is suitable here without conversion, because no buildings are added to it.

**Further start values and readings** (chosen in slice M1; all may change):

- Sector limits are tested against the true position: slant range, azimuth and elevation angle from the radar; the region by ground distance.
- A range beyond the region is cut at its edge, with the notice `range.clipped-to-region`. The farthest range is 1,000 km (`MaximumRangeMetres`).
- A request that names an aircraft and gives no time means now (`MtiOptions.Clock`).
- False alarms: `FalseAlarmsPerScan` is the mean number. They lie evenly in range and azimuth, at sea level (air: 2 to 11 km), approaching and receding in turn, at 1 to 10 times the smallest speed. They have no track. Their elevation comes from the radar's local frame, which also turns every plot into a position. A false plot is left out, and nothing takes its place, if its range has no place at that height (nearer than the radar is above it), or if that place is outside the sector's elevations or the region. So a scan can have fewer than the mean number.
- Profiles other than `mti/1` need another `ProfileName`.
- The azimuth of a plot has no error in elevation: the elevation angle is the true one.

**Terrain masking** (start values of slice M1):

- The line from the radar to the top of the target (position height plus target height) is compared with the ground above sea level, over an Earth of 4/3 x 6,371 km, in steps of the grid spacing. A target whose top is below the ground is hidden.
- Ground within one spacing of the target hides nothing: the grid cannot tell it from the ground under the target.
- The detail asked is 90 m (`TerrainDetailMetres`), and a 2,000th of the range beyond 180 km. A grid then has about 5 million corners at 100 km, and 16 million at most, well below the 64 million of the terrain builder.
- The terrain is asked for the area of the sector, not of the targets: a source may choose its data by the area, and the result must not depend on the targets. For ground targets it reaches 15 m farther on every side, because the slope under a target is read on both sides of it.
- A surface model is asked for without objects. Credits, notices and vertical datum of the terrain go into the product; its origin is named in the notice `mti.terrain`. Where the grid has no height, nothing is hidden and `mti.terrain-gaps` says so.
- With a `GeoSceneSource`, a sector that no single elevation source covers out to its range is refused with `DataUnavailableException`; `mti.terrain-gaps` only covers holes beyond that.
- A grid's heights count from the plane of its frame; the mask turns them into heights above sea level, to within 1 m at every range up to 1,000 km. The frame gives them at five places of each line of sight, and a curve of the fourth degree gives them between. Asking the frame at every step would take many times as long.
- **Limit:** the line of sight is a parabola over the enlarged Earth, not an exact straight line. It is up to 16 m too high at 400 km and 75 m at 1,000 km (radar at 3 to 15 km, targets up to 20 km high), so a ridge can fail to hide a target by that much. The real refraction of a day differs from the factor 4/3 by more.
- A target that stands on the ground (`Target.StandsOnGround`) gets the ground of the terrain at its place before anything else: sector, slant range, elevation, visibility, plot and track. Where the grid has no height there, it is treated as without terrain (`mti.terrain-gaps`). Without terrain its height is taken as 0 m, so range and position are off by the ground's height; the notice `mti.ground-height-assumed` says so. On a ground model it climbs with the terrain, by the same rule as in `Sar`: [page 58](58-climb-of-roads.md).

**The place for a tracker:**

```csharp
public interface ITrackSource {
    ValueTask<IReadOnlyList<Track>> GetTracksAsync(TrackContext context, CancellationToken ct);
}
```

`TrackContext` offers the scan's plots, its sector, radar and time, and the targets that passed the sector and visibility checks. The first implementation, `SimulationTracks`, uses the targets and ignores the plots. A later tracker uses the plots and ignores the targets. A tracker keeps memory from scan to scan, so its results depend on the scans before. That state belongs to the tracker object, one per radar and type; the rest of the library stays free of it.

## PPI

```csharp
public sealed class PpiRadar {
    public PpiRadar(ISceneSource scenes, IPlatformSource? platforms = null, PpiOptions? options = null);
    public ValueTask<SpokeSet> ScanAsync(PpiRequest request, CancellationToken ct = default);
}
```

- The beam is narrow sideways and tall: by default it covers everything from straight down to 10 degrees above the horizontal. The elevation opening is always one row here; the beam width applies sideways only.
- Each spoke walks outward over the terrain and keeps the steepest angle seen so far. Ground or an object below that angle is hidden. This is the standard line-of-sight walk for terrain visibility; it costs one pass per spoke and needs no ray tracer.
- Several walks per spoke (start value 4) cover the beam's width, and their mean goes into the blocks. Blocks count slant range.
- **Value:** the sum over the visible pieces of surface in a block of *strength by class x sine of the angle between beam and surface x area of the piece*, divided by the block's own area (*range x beam width in radians x block length*). Weighting by area means that finer steps along a walk do not change the brightness. The result goes on a logarithmic scale from −40 to 0 dB onto 1 to 1023; 0 means no echo, also where terrain or a building hides the ground, because a radar measures nothing there either. Blocks beyond the region or the loaded terrain are `OutsideCoverage`. The strengths are a small invented table, `ppi/1`, for the same surface classes as in SAR. Each module keeps its own table, because modules do not depend on each other.
- **How the walk adds up:** seen from the radar, strength times sine times area is the same as *strength x distance x the elevation angle that the piece fills*. So the walk only adds by how much the steepest angle grows. The result does not depend on the step, and walls and slopes need no rule of their own.
- **The last block** is shorter if the range is no multiple of the block length. The walk's last step reaches beyond the range; the echo from there is left out, as the area of the block ends there too.
- **Echoes above 0 dB** (a wall that faces the radar) stay at 1023, and any echo below −40 dB is 1, so that 0 always means none.
- The block length sets the detail asked of the scene, which is the spacing of the terrain. It is never finer than 1/2,000 of the range, so that a long range with short blocks does not load terrain without a limit.
- **Objects in the walk:** a map of square cells as long as that detail holds the material of the ground and the top of what stands there; a cell takes what covers its centre. A building narrower than a cell is drawn along its outline, or it would hide nothing. A sloping roof counts with the middle of its height, a mast with its shaft only. A bridge deck is seen but hides nothing. A tree or car smaller than a cell shows by chance; many of them cover the right share.
- **Gaps in the terrain:** nothing is hidden there, their blocks are `NotObserved`, and a notice says so (`ppi.terrain-gaps`).
- **Refraction:** the walk uses an Earth radius enlarged by 4/3, as MTI does, so that both agree on what is hidden when one is drawn over the other.
- **Towns:** for blocks of 30 m and longer (start value, an option) PPI asks for objects as areas (`Objects = AsAreas`, see [20-shared-types.md](20-shared-types.md)). At 50 km a beam 1 degree wide is about 870 m across, and single buildings and roads do not show. Shorter blocks get single objects. Known limits of the areas:
  - One assumed height, 5 m, for village and city alike.
  - Buildings outside mapped built-up areas are missing.
  - On a ground model woods have no height, so they hide nothing.
  - Bridge decks are missing. A deck is 3 to 13 m wide, a block here at least 30 m long and at 50 km about 870 m across. A plain surface model partly holds the larger bridges already. Building the decks took 35 to 45 s of a traced picture of 50 km (measured 2026-12-23, about 2,500 decks).

**Areas against single buildings, measured on real data** (2026-12-23, test place, range 10 km, blocks of 30 m, ground estimated with the earlier `ground/1`, `PpiMeasurements`): with 5 m, 0.03 to 0.04 percent of all blocks are hidden in one picture and visible in the other from 1,500 m, and none from 3,000 m. The limit was 5 percent, so 5 m stays. This says little about a low radar: from these heights only 0.15 to 0.2 percent of the blocks are hidden at all. How low a radar can be before the difference matters is not measured.

**Towns as areas are a little brighter.** In the same measurement the mean echo of the built-up blocks is 1.2 dB higher than with single buildings from 1,500 m (11,790 blocks) and 1.1 dB higher from 3,000 m (8,038 blocks). On a scale of 40 dB that is about 3 percent, and it is accepted.

**Which terrain.** A wide picture is better served by the surface itself than by estimated ground with mean town heights on top. So PPI chooses its policy by detail (see [30-data-sources.md](30-data-sources.md)): for blocks of 30 m and longer a surface model is used as it is, without buildings; for finer blocks the ground is estimated and buildings are added. A ground model always gets its buildings (short blocks) or built-up areas (long blocks).

## Exchange formats

The first version returns the types above and writes no radar exchange format. A writer becomes its own optional package when a real consumer names a format and edition, so the core types owe nothing to any of them. [Note 43](../43-radar-products-radar-formats.md) recommends the same and lists which format fits which product. ASTERIX CAT048 and CAT062 come with reuse terms that exclude commercial purposes; that must be settled before such a writer is built.
