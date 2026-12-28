# Use in a C# backend with a web frontend

classification: [ATTN-PUBLIC]

- **Scope:** How do I use the library in a C# backend with a web frontend?
- **Keywords:** backend, ASP.NET Core, frontend, Angular, lifetime, singleton, cancellation, memory, 64-bit numbers, JSON, cache, retry, HTTP status, credits, graphics card
- **Status:** current
- **Updated:** 2026-12-28
- **Sources:** `src/Xpleria.Xraypro.World/WorldOptions.cs`, `src/Xpleria.Xraypro.Sar/SarImager.cs`, `src/Xpleria.Xraypro.Sar/Output/PngWriter.cs`, `src/Xpleria.Xraypro.Core/Products.cs`, `src/Xpleria.Xraypro.Core/Errors.cs`

## A first web program, without any data

Weather and air targets need no map and no terrain, so this runs as it stands. In the clone:

```text
dotnet new web -o ../RadarWeb
dotnet add ../RadarWeb/RadarWeb.csproj reference src/Xpleria.Xraypro.Weather/Xpleria.Xraypro.Weather.csproj src/Xpleria.Xraypro.Mti/Xpleria.Xraypro.Mti.csproj src/Xpleria.Xraypro.World/Xpleria.Xraypro.World.csproj
```

Put this into `../RadarWeb/RadarErrors.cs`:

```csharp
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Xpleria.Xraypro.Core;

/// <summary>Turns the library's errors into answers of the web server.</summary>
public static class RadarErrors
{
    public static void Answer(WebApplication app) => app.Use(async (context, next) =>
    {
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Nobody is waiting.
        }
        catch (XrayproException error) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = error switch
            {
                InvalidRequestException => StatusCodes.Status400BadRequest,
                RequestTooLargeException => StatusCodes.Status413PayloadTooLarge,
                DataUnavailableException { MayRetry: true } => StatusCodes.Status503ServiceUnavailable,
                DataUnavailableException => StatusCodes.Status404NotFound,
                _ => StatusCodes.Status500InternalServerError,
            };
            await context.Response.WriteAsJsonAsync(new { message = error.Message }, context.RequestAborted);
        }
    });
}
```

and this into `../RadarWeb/Program.cs`:

```csharp
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.Weather;
using Xpleria.Xraypro.World;

var start = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

// One radar aircraft. Add yours before the first request.
var world = new RadarWorld(new WorldOptions { Seed = 1 });
world.AddOrUpdate(new RadarPlatform(
    "radar-1",
    new RacetrackTrajectory(
        centre: new GeoPoint(47.6, 9.4), heightMetres: 8000, speedMetresPerSecond: 150, legHeadingDegrees: 90,
        legLengthMetres: 60_000, turnRadiusMetres: 10_000, start: start),
    RegionRadiusMetres: 200_000));

// Create them once and use them for all requests.
var weather = new WeatherRadar(new WeatherField(new WeatherFieldOptions { Seed = 1 }), world);
var targets = new MtiRadar(world, world);

var app = WebApplication.CreateBuilder(args).Build();
RadarErrors.Answer(app);

// The time is fixed here, so that the answer is always the same. Without it a request means now.
app.MapGet("/weather/{aircraft}", async (string aircraft, CancellationToken ct) => Results.Ok(
    await weather.ScanAsync(
        new WeatherRequest
        {
            PlatformId = aircraft,
            Time = start,
            BlockLengthMetres = 500,
            Scan = Scan.Create(new Sector(
                CentreAzimuthDegrees: 0, AzimuthOpeningDegrees: 360,
                CentreElevationDegrees: 0, ElevationOpeningDegrees: 2,
                MinimumRangeMetres: 0, MaximumRangeMetres: 150_000), 2),
        },
        ct)));

app.MapGet("/targets/{aircraft}", async (string aircraft, CancellationToken ct) => Results.Ok(
    await targets.ScanAsync(
        new MtiRequest
        {
            PlatformId = aircraft,
            Type = TargetType.Air,
            Time = start,
            Scan = Scan.Create(new Sector(
                CentreAzimuthDegrees: 0, AzimuthOpeningDegrees: 360,
                CentreElevationDegrees: 0, ElevationOpeningDegrees: 60,
                MinimumRangeMetres: 0, MaximumRangeMetres: 200_000), 2),
        },
        ct)));

await app.RunAsync();
```

Then run it with `dotnet run -c Release --project ../RadarWeb --urls http://127.0.0.1:5000` and open `http://127.0.0.1:5000/weather/radar-1` or `/targets/radar-1`. Ground and ship targets, the ground picture and SAR images need a map and terrain.

A tracker of your own with memory needs an `MtiRadar` for each aircraft and kind of target; see [Mti](50-mti.md#options-you-need).

## What comes back

`SpokeSet` and `MtiScan` can be returned as they are; `System.Text.Json`, which ASP.NET Core uses, writes all of it. Shortened, from `/weather/radar-1`:

```json
{"quantity": 1, "sectorAngleDegrees": 360, "beamWidthDegrees": 2, "spokeSpacingDegrees": 2,
 "spokes": [{"azimuthDegrees": 0, "elevationDegrees": 0, "azimuthOpeningDegrees": 2, "elevationOpeningDegrees": 2,
             "startRangeMetres": 0, "blockLengthMetres": 500, "blocks": [0, 0], "states": null}],
 "info": {"time": "2026-06-01T12:00:00+00:00", "seeds": [{"purpose": "weather", "value": "1"}],
          "radar": {"platformId": "radar-1", "headingDegrees": 90},
          "credits": [], "profiles": [], "notices": []}}
```

`blocks` is an array of numbers. Kinds such as `quantity`, `type` or `reference` are written as numbers; add `JsonStringEnumConverter` if the frontend should get names. An unknown aircraft gets 400: `{"message":"platformId: the identity of an aircraft in the world is expected."}`.

Sizes measured with the two programs on 2026-12-23, without and with gzip:

| Request | Content | JSON | gzip |
| --- | --- | --- | --- |
| Weather, as above | 180 spokes of 300 blocks | 140 KB | 5 KB |
| Air targets, as above | 60 plots, 65 tracks | 47 KB | 11 KB |
| Ground, 20 km, blocks of 50 m | 360 spokes of 400 blocks | 532 KB | 101 KB |

The size follows the number of spokes and blocks, and of targets. ASP.NET Core does not compress by itself; switch on response compression if the line is slow.

## With map and terrain

This program needs your files, as described on [Geo](20-geo.md). Add the references to `Geo`, `Ppi` and `Sar` the same way, and put `RadarErrors.cs` (above), `RadarService.cs` (the first block under [Create once, keep](#create-once-keep)) and `Heights.cs` (under [Draw the ground picture](#draw-the-ground-picture)) beside it.

```csharp
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Ppi;
using Xpleria.Xraypro.World;

var builder = WebApplication.CreateBuilder(args);

// The map, with the credit that its licence asks for.
var map = new PbfMapSource("data/region.osm.pbf", new SourceDescriptor(new DataCredit
{
    SourceId = "osm",
    AttributionText = "© OpenStreetMap contributors",
    LicenceName = "ODbL 1.0",
    LicenceUrl = new Uri("https://opendatacommons.org/licenses/odbl/1-0/"),
    DatasetUrl = new Uri("https://www.openstreetmap.org/copyright"),
    DatasetVersion = "2026-12-21",
    Duties = LicenceDuties.Attribution | LicenceDuties.ShareAlikeData,
}), "cache");

// A folder of elevation tiles. The descriptor says what is in them; the library does not guess.
const string Holders = "© DLR e.V. 2010-2014 and © Airbus Defence and Space GmbH 2014-2018 provided under COPERNICUS "
    + "by the European Union and ESA; all rights reserved";
var elevation = new ElevationTileSource("data/glo30", new ElevationDescriptor(
    new SourceDescriptor(new DataCredit
    {
        SourceId = "cop-dem-glo30",
        AttributionText = Holders + ".",
        AdaptedAttributionText = "produced using Copernicus WorldDEM-30 " + Holders,
        LicenceName = "Licence for Copernicus DEM instance COP-DEM-GLO-30-F",
        LicenceUrl = new Uri("https://documentation.dataspace.copernicus.eu/APIs/SentinelHub/Data/DEM/resources/license/License-COPDEM-30.pdf"),
        DatasetUrl = new Uri("https://dataspace.copernicus.eu/explore-data/data-collections/copernicus-contributing-missions/collections-description/COP-DEM"),
        DatasetVersion = "2021",
        Duties = LicenceDuties.Attribution | LicenceDuties.NoteChanges,
    }),
    Kind: ElevationKind.Surface, Crs: ElevationCrs.Wgs84, NativeSpacingMetres: 30,
    Datum: new VerticalDatum("EGM2008"), StandardErrorMetres: null), new ElevationCacheOptions("cache"));

var radar = new RadarService(map, [elevation], cacheFolder: "cache", seed: 1);
radar.World.AddOrUpdate(new RadarPlatform(
    "radar-1",
    new RacetrackTrajectory(
        // The place is an example. It should lie well inside your map and terrain, by more than the range you ask for.
        centre: new GeoPoint(47.85, 9), heightMetres: 8000, speedMetresPerSecond: 150, legHeadingDegrees: 90,
        legLengthMetres: 10_000, turnRadiusMetres: 5_000, start: new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero)),
    RegionRadiusMetres: 200_000));
builder.Services.AddSingleton(radar);

var app = builder.Build();

// Before the first user comes: sort the map and list the tiles.
await map.PrepareAsync(app.Lifetime.ApplicationStopping);
await elevation.PrepareAsync(app.Lifetime.ApplicationStopping);

RadarErrors.Answer(app);
app.MapGet("/ground/{aircraft}", async (RadarService service, string aircraft, CancellationToken ct) =>
{
    Scan scan = PpiRequest.TallBeam(
        centreAzimuthDegrees: 0, azimuthOpeningDegrees: 360, beamWidthDegrees: 1,
        minimumRangeMetres: 0, maximumRangeMetres: 20_000);
    SpokeSet spokes = await service.GroundAsync(aircraft, scan, ct);
    double height = await Heights.AboveGroundAsync(elevation, spokes.Info.Radar!, ct);
    return Results.Ok(new { heightAboveGroundMetres = height, spokes });
});

await app.RunAsync();
```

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

### With a graphics card

If the service container makes your `SarImager`, these lines give it [the card](70-sar.md#with-a-graphics-card). The container needs your `ISceneSource` as well:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Gpu;
using Xpleria.Xraypro.Sar.Tracing;

// The card starts here and not with the first request. Without a suitable card this does not throw.
var card = new VulkanRayTracer();
services.AddSingleton<IRayTracer>(_ => card);
services.AddSingleton<SarImager>();
```

- **The container disposes the tracer,** because a factory hands it over, but only if it was asked for at least once. Otherwise the end of the process releases the card.
- **`RadarService` above makes its imager itself.** Give it the tracer as a parameter, and pass that on to `SarImager` as `tracer`.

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
- **Caches in memory** have limits of their own: `ElevationCacheOptions.MemoryLimitBytes` (512 MiB for each source), `PbfMapSource.TileCacheBytes` (256 MB), `GeoSceneSource.MaxCachedWaterBytes`, and `MaxCachedWaterBytes`, `MaxCachedRoadBytes` and `MaxCachedRouteBytes` in `WorldOptions`.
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

Wrong options and flight paths (`WorldOptions`, `RadarPlatform`, the trajectories, `PpiOptions`, `MtiOptions`) throw `ArgumentException`, which is no `XrayproException`. They are mistakes of the program, not of a request; let the server fail at its start. `SarOptions` throws `InvalidRequestException`.

## Send numbers to JavaScript

A JavaScript number is exact only up to 2^53, and seeds, track numbers and target ids have 64 bits. `Track.Number`, `Plot.TargetId` and the seeds in `ProductInfo` are therefore written as text by `System.Text.Json`. Keep them as `string` in the frontend; do not convert them. For your own fields with 64 bits, such as a seed in a request, do the same.

## Draw the ground picture

A spoke counts its blocks along the line of sight, but a map shows distance on the ground. To place a block you need the height of the radar above the ground, which the product does not carry: it has the height above sea level. Read the terrain height below the aircraft from your elevation source and send the difference with the spokes. `RadarService` does not keep the source, so keep your own reference to it, as the program above does.

```csharp
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;

public static class Heights
{
    /// <summary>The height of the radar above the terrain below it; above sea level where there is no terrain.</summary>
    public static async Task<double> AboveGroundAsync(IElevationSource elevation, PlatformState radar, CancellationToken ct)
    {
        GeoPosition at = radar.Position;
        var around = new GeoBounds(
            at.LatitudeDegrees - 0.0005, at.LongitudeDegrees - 0.0005,
            at.LatitudeDegrees + 0.0005, at.LongitudeDegrees + 0.0005);
        ElevationGrid grid = await elevation.GetElevationAsync(around, elevation.Descriptor.NativeSpacingMetres, ct);
        float[] known = [.. grid.Heights.ToArray().Where(float.IsFinite)];
        return at.HeightMetres - (known.Length > 0 ? known.Average() : 0);
    }
}
```

A block that starts `slant` metres from the radar lies `Math.Sqrt(slant * slant - height * height)` metres from the point below it; blocks with `slant` below `height` are nearer than the ground. This takes the ground as flat at that height, so high ground far from the centre is drawn a little out of place. See [Ppi](60-ppi.md#range-on-the-ground).

## What may be cached

- **A finished product** may be kept and served again if the request states everything: time, radar state or aircraft, scan or area, options and `MeasurementSeed`. It stays right until the library version, the data files, the world's options or the path of the aircraft change. Put these into the key.
- **A request without a time means now.** Give it a time if you want to cache it, for example rounded to the second.
- **An image series** (`SarSeries`): keep it with the first image, so that a later one fits.
- **The cache folder** may stay between starts. It is built again if you delete it while the application is stopped, which costs the time of the first start.
- **Credits belong to the product.** Store and send `Info.Credits` with it.

## Show the credits

Show `Info.Credits.ToDisplayText()` beside every picture. The PNG file carries the credits as well, but a browser does not show them. What the licences ask for is on the page about [Geo](20-geo.md#duties-that-come-with-the-data).

## Slow cores on Windows

On processors with two kinds of cores, Windows slows down programs without a visible window. Measured on an Intel Core i7-12700K, 1 x 1 km at 0.5 m, with an earlier version of the library (the ratio is what counts): 3.9 to 7.4 s, against 0.83 to 0.93 s with throttling switched off for the process or with a priority above normal. A real Windows service was not tested.

The library changes neither, because both belong to the whole process. An application can switch the throttling off for itself with the Windows function `SetProcessInformation` and `ProcessPowerThrottling`.
