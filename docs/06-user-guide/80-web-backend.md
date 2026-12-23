# Use in a C# backend with a web frontend

classification: [ATTN-PUBLIC]

- **Scope:** How do I use the library in a C# backend with a web frontend?
- **Keywords:** backend, ASP.NET Core, frontend, Angular, lifetime, singleton, cancellation, memory, 64-bit numbers, JSON, cache, retry, HTTP status, credits
- **Status:** current
- **Updated:** 2026-12-23
- **Sources:** `src/Xpleria.Xraypro.World/WorldOptions.cs`, `src/Xpleria.Xraypro.Sar/SarImager.cs`, `src/Xpleria.Xraypro.Sar/Output/PngWriter.cs`, `src/Xpleria.Xraypro.Core/Products.cs`, `src/Xpleria.Xraypro.Core/Errors.cs`

## Create once, keep

All service objects may be used by several threads at once and are meant to live as long as the application. They hold the caches: a new object starts slowly again. In ASP.NET Core register them as singletons.

```csharp
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Scenes;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.Ppi;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Output;
using Xpleria.Xraypro.Weather;
using Xpleria.Xraypro.World;

/// <summary>Create it once, when the application starts, and use it for all requests.</summary>
public sealed class RadarService
{
    private readonly WeatherRadar _weather;
    private readonly MtiRadar _targets;
    private readonly SarImager _images;
    private readonly PpiRadar _ground;

    public RadarService(IMapSource map, IReadOnlyList<IElevationSource> elevation, string cacheFolder, ulong seed)
    {
        World = new RadarWorld(new WorldOptions { Seed = seed }, map);
        var scenes = new GeoSceneSource(map, elevation, props: World, cacheFolder: cacheFolder);
        _weather = new WeatherRadar(new WeatherField(new WeatherFieldOptions { Seed = seed }), World);
        _targets = new MtiRadar(World, World, scenes);
        _images = new SarImager(scenes, World, new SarOptions { MaxConcurrentImages = 1, MaxMemoryBytes = 2_000_000_000 });
        _ground = new PpiRadar(scenes, World);
    }

    /// <summary>Add and remove the radar aircraft here.</summary>
    public RadarWorld World { get; }

    public async Task<SpokeSet> WeatherAsync(string aircraft, Scan scan, CancellationToken ct) =>
        await _weather.ScanAsync(new WeatherRequest { PlatformId = aircraft, Scan = scan }, ct);

    public async Task<MtiScan> TargetsAsync(string aircraft, TargetType type, Scan scan, CancellationToken ct) =>
        await _targets.ScanAsync(new MtiRequest { PlatformId = aircraft, Type = type, Scan = scan }, ct);

    public async Task<SpokeSet> GroundAsync(string aircraft, Scan scan, CancellationToken ct) =>
        await _ground.ScanAsync(new PpiRequest { PlatformId = aircraft, Scan = scan }, ct);

    public async Task<ProductInfo> ImageAsync(
        string aircraft, SarInputs inputs, double pixelSpacingMetres, Stream png, CancellationToken ct)
    {
        Resolved<SarArea> area = await _images.ResolveAsync(inputs, aircraft, ct: ct);
        return await _images.RenderAsync(
            new SarRequest { Area = area.Value, PixelSpacingMetres = pixelSpacingMetres }, new PngWriter(png), ct);
    }
}
```

- **At the start,** call `PrepareAsync` of the map and the elevation sources, before the first user comes. Sorting a new map takes minutes.
- **Keep one `SarImager`.** Two do not know of each other, and each would take its own cores and memory.

## Cancel

Pass the token of the web request (`HttpContext.RequestAborted`) to every call. A closed browser tab then stops the work, also while an image waits for its turn.

## The demo shows it

The [demo](../../samples/Xpleria.Xraypro.Demo/README.md) is a small ASP.NET Core backend with one page. Read [DemoApp.cs](../../samples/Xpleria.Xraypro.Demo/DemoApp.cs) and [page.html](../../samples/Xpleria.Xraypro.Demo/page.html) beside this page. What it does:

- **One request and one state for each product.** A slow product does not hold up a fast one, and one that fails does not take the others away. The old picture stays until the new answer is there; after a failure it is removed, so that nothing old is shown as new.
- **Order.** Aircraft, weather and air targets are asked for at once. With map data, ground targets come first, then ships, then the water outlines and the ground picture together. The slow products then do not all start at the same time.
- **Ask again.** For a 503 the page asks the same again after 3 s, without a limit, and says that it is still preparing. The server does not repeat by itself.
- **Cancel.** The page aborts its requests; the server passes the abort on through `CancellationToken`.
- **A long image** is a job: `POST` starts it, `GET` asks how far it is, `DELETE` cancels it. The page asks, because the library has no job queue.
- **Start.** The map is sorted and the first ground targets and ships are asked for in the background, so that the page works meanwhile.

## Limit memory and load

- **One image:** `SarOptions.MaxMemoryBytes`, 2 GB by default. Every image at the same time counts for itself, so two of them can take twice as much. The process can need more for a while, because .NET does not give memory back at once.
- **Ask first:** `SarImager.Estimate` answers at once, without loading data. Use it to refuse an image or to suggest a coarser pixel.
- **Caches in memory** have limits of their own: `ElevationCacheOptions.MemoryLimitBytes` (512 MiB for each source), `GeoSceneSource.MaxCachedWaterBytes`, and `MaxCachedWaterBytes`, `MaxCachedRoadBytes` and `MaxCachedRouteBytes` in `WorldOptions`.
- **Long images** are better a job that the frontend asks about than one long web request. The library has no job queue.

## Send an image

`PngWriter` writes asynchronously and row by row, so it can write straight into the response. But once the first bytes are out, an error can only break the response off. If you want clean errors, write to a file or a `MemoryStream` first.

## Ask again

**A refusal with `MayRetry` is normal on the first request for ground targets in a wide area.** Their routes are built then, and a request stops after 30 s (`WorldOptions.RouteTimeout`). Finished routes are kept, and the next attempt goes on from there. Measured with a radius of 50 km: refused once after 30 s, then answered in 13 s.

```csharp
using Xpleria.Xraypro.Core;

public static class Patience
{
    /// <summary>Repeats a request, but only if the library says that this can help.</summary>
    public static async Task<T> AskAgainAsync<T>(Func<Task<T>> request, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await request();
            }
            catch (DataUnavailableException refused) when (refused.MayRetry && attempt < 4)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
        }
    }
}
```

In a web application it is often better to answer 503 with `Retry-After` and let the frontend ask again. Do not repeat a request when `MayRetry` is false: the data is missing and stays missing.

## Answer errors

| Exception | Usual HTTP status |
| --- | --- |
| `InvalidRequestException` | 400, with `Field` |
| `RequestTooLargeException` | 400 or 413, with what would fit |
| `DataUnavailableException`, `MayRetry` true | 503 |
| `DataUnavailableException`, `MayRetry` false | 404 |
| `OperationCanceledException` | none; nobody is waiting |

## Send numbers to JavaScript

A JavaScript number is exact only up to 2^53, and seeds, track numbers and target ids have 64 bits. `Track.Number`, `Plot.TargetId` and the seeds in `ProductInfo` are therefore written as text by `System.Text.Json`. Keep them as `string` in the frontend; do not convert them. For your own fields with 64 bits, such as a seed in a request, do the same.

## Draw the ground picture

A spoke counts its blocks along the line of sight, but a map shows distance on the ground. To place a block you need the height of the radar above the ground, which the product does not carry: it has the height above sea level. The demo reads the terrain height below the aircraft from the elevation source (`IElevationSource.GetElevationAsync`) and sends the difference with the spokes. It draws the ground as flat at that height; high ground far from the centre is then drawn a little out of place. See [Ppi](60-ppi.md#range-on-the-ground).

## What may be cached

- **A finished product** may be kept and served again if the request states everything: time, radar state or aircraft, scan or area, options and `MeasurementSeed`. It stays right until the library version, the data files, the world's options or the path of the aircraft change. Put these into the key.
- **A request without a time means now.** Give it a time if you want to cache it, for example rounded to the second.
- **An image series** (`SarSeries`): keep it with the first image, so that a later one fits.
- **The cache folder** may stay between starts. It is built again if you delete it while the application is stopped, which costs the time of the first start.
- **Credits belong to the product.** Store and send `Info.Credits` with it.

## Show the credits

Show `Info.Credits.ToDisplayText()` beside every picture. The PNG file carries the credits as well, but a browser does not show them. What the licences ask for is on the page about [Geo](20-geo.md#duties-that-come-with-the-data).

## Slow cores on Windows

On processors with two kinds of cores, Windows slows down programs without a visible window. Measured on an Intel Core i7-12700K, 1 x 1 km at 0.5 m, before double reflections were added: 3.9 to 7.4 s, against 0.83 to 0.93 s with throttling switched off for the process or with a priority above normal. A real Windows service was not tested.

The library changes neither, because both belong to the whole process. An application can switch the throttling off for itself with the Windows function `SetProcessInformation` and `ProcessPowerThrottling`.
