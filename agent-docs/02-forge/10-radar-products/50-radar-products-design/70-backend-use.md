# Use from a C# backend

classification: [ATTN-PUBLIC]

- **Scope:** How does a C# backend register, limit, cancel and stream the library's work, and handle its errors?
- **Keywords:** backend, dependency injection, ASP.NET Core, thread safety, cancellation, streaming, limits, errors, logging
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [requirements, "Purpose"](../../../../docs/02-requirements.md); the other pages of this design

Proposed.

## Registration

All services are ordinary classes with constructors, safe for use from several threads, and meant to live as long as the application. The library needs no container and starts no background service.

```csharp
services.AddSingleton<IMapSource>(new OsmFileSource("data/area.osm.pbf"));
services.AddSingleton<IElevationSource>(new GeoTiffElevationSource("data/ground", descriptor));
services.AddSingleton<RadarWorld>(sp => new RadarWorld(worldOptions, sp.GetRequiredService<IMapSource>()));
services.AddSingleton<ITargetSource>(sp => sp.GetRequiredService<RadarWorld>());
services.AddSingleton<IPlatformSource>(sp => sp.GetRequiredService<RadarWorld>());
services.AddSingleton<IPropSource>(sp => sp.GetRequiredService<RadarWorld>());
services.AddSingleton<ISceneSource, GeoSceneSource>();
services.AddSingleton<SarImager>();
```

A separate registration package was considered and left out: it would depend on every module to save these few lines. The demo program shows them in full.

## Threads

- Service objects have no changeable state except the list of aircraft and the caches, and both are safe under concurrent use.
- Options are read once, at construction. Results are immutable.
- Several requests at once give the same results as one after another.

## Limiting the load

One large image can occupy every core for minutes. `SarOptions` therefore has:

| Option | Meaning | Proposed default |
| --- | --- | --- |
| `MaxDegreeOfParallelism` | Cores for one image | All but one |
| `MaxConcurrentImages` | Images worked on at once; others wait and can be cancelled while waiting | 1 |
| `MaxPixels`, `MaxMemoryBytes` | Largest image accepted | Set after the first measurement |

`Estimate` answers without loading data, so a backend can warn the user or suggest a coarser pixel before starting.

## Cancellation, progress, streaming

- Every method that can take noticeable time accepts a `CancellationToken`. In a web backend that is the request's own token, so a closed browser tab stops the work.
- Progress is reported per phase, with the finished fraction.
- `ISarImageSink` receives finished rows in order. The PNG writer is such a sink and can write straight into a response body. Once the first bytes are sent, a later error can only break off the response. A backend that prefers clean errors uses the variant that returns a whole `SarImage`.
- **Several images along a line** are the application's loop. Passing the `SarSeries` of the first result to the following requests avoids seams (see [53-sar-area-and-neighbours.md](53-sar-area-and-neighbours.md)).
- For long images the backend should start a job and let the frontend ask for the result. The library offers what that needs (estimate, progress, cancellation) but has no job queue of its own.

## Errors

| Situation | Exception | Usual HTTP answer |
| --- | --- | --- |
| Self-crossing polygon, sector out of range, missing direction reference or beam width, impossible SAR geometry, area outside the region, unknown aircraft | `InvalidRequestException`, with the field name | 400 |
| Image above the limits | `RequestTooLargeException`, with the estimate and a pixel spacing that would fit | 413 or 400 |
| Data missing or unreadable | `DataUnavailableException`, with source, area and whether trying again may help | 503 or 404 |
| Cancelled | `OperationCanceledException` | none |

All but the last derive from `XrayproException`. A result that is valid but limited, for example with estimated heights or no road data, is not an error; it carries notices.

## Logging and measurement

The base library's `ActivitySource` and `Meter` report durations, rays per second and cache hits. They cost nothing when nobody listens and need no logging package.

## Credits in a web frontend

A frontend must show the credits with the picture. `ProductInfo` is plain data and serialises to JSON, so the backend sends the image and its `ProductInfo`, and the frontend shows `CreditSet.ToDisplayText()` beside it. The PNG file contains the credits as well, for users who save it.
