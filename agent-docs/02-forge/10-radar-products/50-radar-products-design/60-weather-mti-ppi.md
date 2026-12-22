# Weather, MTI and PPI

classification: [ATTN-PUBLIC]

- **Scope:** How do weather, MTI and PPI sample a sector, and what do they return?
- **Keywords:** weather, MTI, GMTI, PPI, plots, tracks, tracker, spokes, blocks, visibility, horizon, sector
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [requirements](../../../../docs/02-requirements.md); [20-shared-types.md](20-shared-types.md); [40-simulation.md](40-simulation.md)

Proposed. Numbers, accuracies and value scales come with part B.

## Common shape

Each product is one class with one method. The request names the radar (an aircraft identity, or a `PlatformState` for use without `World`), a `Sector` and an optional time. The result is complete and immutable, and carries a `ProductInfo`.

These results are small. A full circle of 360 spokes with 1,000 blocks of 2 bytes takes about 0.7 MB. So they are returned whole, and only SAR images are streamed.

## Weather

```csharp
public sealed class WeatherRadar {
    public WeatherRadar(IWeatherField field, IPlatformSource? platforms = null);
    public ValueTask<SpokeSet> ScanAsync(WeatherRequest request, CancellationToken ct = default);
}

public interface IWeatherField {
    float IntensityAt(in GeoPosition position, DateTimeOffset time);   // 0..1
}
```

- The built-in field is a function of seed, position and time, like the rest of the world. Rain areas and storm cells arise in fixed cells of space and time, drift with the wind, grow and decay, and have a vertical extent.
- A spoke is a cone from the radar. Each block averages a few sample points across the cone's width and the block's length, so a wide beam blurs small cells, as a real one does.
- The value 0 to 1023 is a rounded, clamped scale; 0 means none. What a step means physically is decided in part B.
- `IWeatherField` lives in `Weather`. An application can supply its own field, for example from recorded weather.
- The terrain does not block weather beams in the first version.

## MTI

```csharp
public enum TargetType { Air = 1, Ground = 2, Maritime = 3 }

public sealed class MtiRadar {
    public MtiRadar(ITargetSource targets, IPlatformSource? platforms = null,
                    IElevationSource? terrain = null, MtiOptions? options = null);
    public ValueTask<MtiScan> ScanAsync(MtiRequest request, CancellationToken ct = default);
}

public sealed record MtiScan : IRadarProduct {
    public required TargetType Type { get; init; }
    public required IReadOnlyList<Plot> Plots { get; init; }
    public required IReadOnlyList<Track> Tracks { get; init; }
    public required ProductInfo Info { get; init; }
}
```

- The request holds a single `TargetType`, not a set, so a mixed scan cannot be expressed. The value 0 is refused.
- **Order of work:** targets of this type in the sector, then range and region limits, visibility, speed towards the radar against the mode's minimum, a random detection decision, and measurement errors.
- **Plot:** time, range, azimuth, speed along the line of sight, position, and errors. **Track:** a stable number, position, speed, course, and type. Plots have no link to the true target; a separate debugging option exposes it. Neither contains a map identity, road name or route (see [30-data-sources.md](30-data-sources.md)).
- The random draws depend on seed, radar, time and target. The same request gives the same plots; the next scan gives new errors.
- **Visibility** uses the terrain when an elevation source is configured, with the usual enlarged Earth radius for refraction. Without one, only the horizon of a smooth Earth hides targets, and a notice says so. A surface model is suitable here without conversion, because no buildings are added to it.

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

- Each spoke walks outward over the terrain and keeps the steepest angle seen so far. Ground or an object below that angle is hidden. This is the standard line-of-sight walk for terrain visibility; it costs one pass per spoke and needs no ray tracer.
- A block's value combines the visible surface, its class, its slope towards the radar and visible objects. 0 means no echo. The range 0 to 1023 is the same as for weather.
- Several walks per spoke cover the beam's width.
- The block length sets the detail asked of the scene. At long range a beam 1 degree wide is about 870 m across at 50 km, so towns arrive as built-up areas with a mean height, not as single buildings.

## Left for part B

- Detection probability, accuracy, minimum speed and revisit time per type; final plot and track fields.
- What the 1024 weather steps stand for, and the structure of realistic storm cells.
- Echo strength per surface class for PPI, shared with SAR where possible.
