# Use from a C# backend

classification: [ATTN-PUBLIC]

- **Scope:** How does a C# backend register, limit, cancel and stream the library's work, and handle its errors?
- **Keywords:** backend, dependency injection, ASP.NET Core, thread safety, cancellation, streaming, limits, errors, logging
- **Status:** forge: active
- **Updated:** 2026-12-28
- **Sources:** [requirements, "Purpose"](../../../../docs/02-requirements.md); the other pages of this design

Approved on 2026-12-22.

## Registration

All services are ordinary classes with constructors, safe for use from several threads, and meant to live as long as the application. The library needs no container and starts no background service.

```csharp
services.AddSingleton<IMapSource>(new OsmFileSource("data/area.osm.pbf"));
services.AddSingleton<IElevationSource>(new ElevationTileSource("data/ground", descriptor));
services.AddSingleton<RadarWorld>(sp => new RadarWorld(worldOptions, sp.GetRequiredService<IMapSource>()));
services.AddSingleton<ITargetSource>(sp => sp.GetRequiredService<RadarWorld>());
services.AddSingleton<IPlatformSource>(sp => sp.GetRequiredService<RadarWorld>());
services.AddSingleton<IPropSource>(sp => sp.GetRequiredService<RadarWorld>());
services.AddSingleton<ISceneSource, GeoSceneSource>();
services.AddSingleton<SarImager>();
```

**With a graphics card** (from slice C2) the last line becomes these. The tracer is made at the start, not with the first request, because starting the card takes about 0.4 s:

```csharp
var card = new VulkanRayTracer();                        // does not throw without a card
services.AddSingleton<IRayTracer>(_ => card);            // made by a factory, so the container disposes it
services.AddSingleton<SarImager>();                      // takes the tracer; without that line it uses the processor
```

The container may be disposed with `Dispose` or `DisposeAsync`; the tracer supports both. Either waits for images still being made. The container disposes only what was asked for at least once. If no image was ever requested, the end of the process releases the card.

A separate registration package was considered and left out: it would depend on every module to save these few lines. The demo program shows them in full.

## Threads

- Service objects have no changeable state except the list of aircraft and the caches, and both are safe under concurrent use.
- Options are read once, at construction. Results are immutable.
- Several requests at once give the same results as one after another.

**Slow cores:** on a processor with two kinds of cores, Windows ran the measuring program almost only on the slow ones, and images took about 4 times as long. A service without a window could meet the same. The library changes neither the priority nor the choice of cores, because they belong to the whole process. What an application can set is added here once the cause is known.

## Limiting the load

One large image can occupy every core for minutes. `SarOptions` therefore has:

| Option | Meaning | Proposed default |
| --- | --- | --- |
| `MaxDegreeOfParallelism` | Cores for one image | All but one |
| `MaxConcurrentImages` | Images worked on at once; others wait and can be cancelled while waiting | 1 |
| `MaxPixels` | Largest image accepted | 110 million: 5 x 5 km at 0.5 m has 100 million, and a few more rows must not refuse it |
| `MaxMemoryBytes` | Memory for one image; checked again when the scene is loaded. If it is short, fewer cores are used before the image is refused | 2 GB: with 19 threads 5 x 5 km at 0.5 m took 0.8 GB delivered to a sink and 1.4 GB turned and returned in memory (whole process, artificial town). The rest is room for real terrain, ground patches and more cores |
| `MaxReflectionMetres` | Greatest distance between the two surfaces of a double reflection, 0 to 1,000 m; 0 leaves them out | 100 m, start value |
| `Brightness` | How bright surfaces are; an own `IBrightnessProfile` is checked when the imager is created | `VisualBrightness` (`visual/2`) |
| `Speckle` | The grain of a real radar image; without it the image shows the mean | On |
| `NoiseFloorDecibels` | The radar's own noise, -100 to 0; null leaves it out | -25, start value |
| `MaxRays` | Rays one image may use; counted while it is made | 4 times the repeated estimate, more where something lies over 500 m above the ground height of the image |
| `FallBackToProcessor` | Use the processor version if the given tracer fails, with the notice `sar.tracer-fallback`. From slice C2 | Yes |

`Estimate` answers without loading data, so a backend can warn the user or suggest a coarser pixel before starting. It does not refuse; `FittingPixelSpacingMetres` equals the requested spacing if the image keeps to the limits.

**Waiting for a place** (`MaxConcurrentImages`):

- The places belong to one `SarImager`. Two imagers do not know of each other, so a backend keeps one for all requests.
- A request that is invalid or too large by its pixels and memory is refused at once, without waiting.
- An image keeps its place from loading its scene until the sink is done, also while a slow receiver holds it back. It gives the place back when it fails or is cancelled.
- A sink must not wait for another image of the same imager: with one place, both would wait forever.
- `MaxMemoryBytes` holds for each image, so two places can take twice as much. It counts the memory of the process. The card's memory has an account of its own ([page 50](50-sar-pipeline.md#memory-of-the-card)).
- An image that waits for the card's memory keeps its place, for 10 s at most.

## Cancellation, progress, streaming

- Every method that can take noticeable time accepts a `CancellationToken`. In a web backend that is the request's own token, so a closed browser tab stops the work.
- Progress is reported per phase, with the finished fraction.
- `ISarImageSink` is told size, placement and credits, then receives finished rows in order, then the final `ProductInfo`, or the reason if the image is broken off after it began (see [50-sar-pipeline.md](50-sar-pipeline.md)). The PNG writer is such a sink and can write straight into a response body. Once the first bytes are sent, a later error can only break off the response. A backend that prefers clean errors uses the variant that returns a whole `SarImage`.
- **Several images along a line** are the application's loop. Resolving the first area gives a `SarSeries`; passing it when the others are resolved avoids seams (see [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md)).
- For long images the backend should start a job and let the frontend ask for the result. The library offers what that needs (estimate, progress, cancellation) but has no job queue of its own.

## Errors

| Situation | Exception | Usual HTTP answer |
| --- | --- | --- |
| Self-crossing polygon, sector out of range, missing direction reference or beam width, impossible SAR geometry, area outside the region, unknown aircraft | `InvalidRequestException`, with the field name | 400 |
| Image above the limits, before or during the work; too many spokes or blocks | `RequestTooLargeException`, with the estimate and what would fit: a pixel spacing for images, a beam width or block length for spokes | 413 or 400 |
| Data missing or unreadable | `DataUnavailableException`, with source, area and whether trying again may help | 503 or 404 |
| A graphics card fails and the fall back is off, or rows are already out | `RayTracerException` | 500 |
| Routes for a first ground scan not ready in time | `DataUnavailableException`, worth trying again | 503 |
| Cancelled | `OperationCanceledException` | none |

All but the last derive from `XrayproException`. A result that is valid but limited, for example with estimated heights or no road data, is not an error; it carries notices.

## Logging and measurement

The base library's `ActivitySource` and `Meter` report durations, rays per second and cache hits. They cost nothing when nobody listens and need no logging package.

## Credits in a web frontend

A frontend must show the credits with the picture. `ProductInfo` is plain data and serialises to JSON, with 64-bit numbers as text, so the backend sends the image and its `ProductInfo`, and the frontend shows `CreditSet.ToDisplayText()` beside it. The PNG file contains the credits as well, for users who save it.
