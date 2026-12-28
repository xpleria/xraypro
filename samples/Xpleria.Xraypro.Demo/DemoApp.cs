using System.Globalization;
using System.Text.Json.Serialization;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.Ppi;
using Xpleria.Xraypro.Sar.Gpu;
using Xpleria.Xraypro.Sar.Tracing;
using Xpleria.Xraypro.Weather;
using Xpleria.Xraypro.World;

namespace Xpleria.Xraypro.Demo;

/// <summary>The web backend: one page and the requests it makes.</summary>
public static class DemoApp
{
    private const string Aircraft = "radar-1";
    private const double RangeMetres = 100_000;
    private const double SurfaceRangeMetres = 25_000;
    private const double PpiGroundRadiusMetres = 10_000;
    private const string Address = "http://127.0.0.1:5080";

    /// <summary>Builds the program; it listens on this machine only unless another address is set.</summary>
    public static WebApplication Create(string[] args)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        if (string.IsNullOrEmpty(builder.Configuration["urls"]))
        {
            builder.WebHost.UseUrls(Address);
        }

        // Enumerations go to the page by name. 64-bit numbers go as text, as the library's types say themselves.
        builder.Services.ConfigureHttpJsonOptions(
            json => json.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

        // Before the card is started, so that a wrong setting leaves none open.
        var scene = new Example(
            builder.Configuration["place"] is { Length: > 0 } chosen ? ParsePlace(chosen) : new GeoPoint(47.65, 9.48),
            WorldSettings(builder.Configuration["traffic"]));
        if (WantsCard(builder.Configuration["graphics-card"]))
        {
            // The container makes it and disposes it.
            builder.Services.AddSingleton<IRayTracer>(_ => new VulkanRayTracer());
        }

        WebApplication app = builder.Build();

        // The card starts here and not with the first image.
        IRayTracer? tracer = app.Services.GetService<IRayTracer>();
        if (tracer is VulkanRayTracer started)
        {
            app.Logger.LogInformation(
                "Graphics card: {Card}", started.UnavailableReason ?? started.DeviceName);
        }

        string cache = builder.Configuration["cache"] is { Length: > 0 } named
            ? named
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "xraypro-demo");
        var data = new MapFiles(builder.Configuration["data"], cache, app.Logger, tracer);
        app.Lifetime.ApplicationStarted.Register(
            () => _ = Task.Run(() => PrepareAsync(data, scene, app.Logger, app.Lifetime.ApplicationStopping)));
        (IReadOnlyList<object> Outlines, string Credits)? water = null;
        var images = new SarJobs(data, app.Logger, app.Lifetime.ApplicationStopping);

        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // The page gave up on the request.
            }
            catch (Exception error) when (!context.Response.HasStarted)
            {
                (int status, string message) = Explain(error);
                if (status == StatusCodes.Status500InternalServerError)
                {
                    app.Logger.LogError(error, "A request failed.");
                }

                context.Response.StatusCode = status;
                await context.Response.WriteAsJsonAsync(new { message }, context.RequestAborted);
            }
        });

        app.MapGet("/", () => Results.Stream(
            typeof(DemoApp).Assembly.GetManifestResourceStream("page.html")!, "text/html; charset=utf-8"));

        app.MapGet("/api/status", () => new
        {
            place = scene.Place,
            time = Example.Start,
            rangeMetres = RangeMetres,
            data = new { state = data.State.ToString(), message = data.Message },
        });

        app.MapGet("/api/aircraft", (string? time) =>
        {
            DateTimeOffset at = Time(time);
            double period = scene.Trajectory.Period.TotalSeconds;
            return new
            {
                state = scene.World.GetState(Aircraft, at),
                regionRadiusMetres = RangeMetres,
                track = Enumerable.Range(0, 121)
                    .Select(i => scene.World.GetState(Aircraft, Example.Start.AddSeconds(period * i / 120)).Position)
                    .ToArray(),
            };
        });

        app.MapGet("/api/mti", async (string? type, string? time, CancellationToken ct) =>
        {
            TargetType kind = type switch
            {
                null or "air" => TargetType.Air,
                "ground" => TargetType.Ground,
                "sea" => TargetType.Maritime,
                _ => throw new InvalidRequestException(nameof(type), "air, ground or sea is expected."),
            };
            MtiRadar radar = kind == TargetType.Air ? scene.Mti : data.Require().Mti;
            MtiScan scan = await radar.ScanAsync(Request(kind, Time(time)), ct);
            return new { product = scan, credits = scan.Info.Credits.ToDisplayText() };
        });

        // The outlines of the larger water areas around the place, so that one can tell where ships are.
        app.MapGet("/api/water", async (CancellationToken ct) =>
        {
            if (water is null)
            {
                var bounds = new GeoBounds(
                    scene.Place.LatitudeDegrees - 0.5, scene.Place.LongitudeDegrees - 0.75,
                    scene.Place.LatitudeDegrees + 0.5, scene.Place.LongitudeDegrees + 0.75);
                var map = await data.Require().Map.GetFeaturesAsync(bounds, MapLayers.Water, ct);
                water = (
                    [.. map.Water.Where(body => Large(body.Outline)).Select(body => (object)new
                    {
                        outline = body.Outline,
                        islands = body.Islands.Where(Large),
                    })],
                    map.Credits.ToDisplayText());
            }

            return new { outlines = water.Value.Outlines, credits = water.Value.Credits };
        });

        app.MapPost("/api/sar", (string? place, double? look, double? size, string? time) =>
        {
            SarJobs.Job job = images.Start(
                string.IsNullOrEmpty(place) ? scene.Place : ParsePlace(place), look ?? 90, size ?? 1_000, Time(time));
            return new { id = job.Id };
        });

        app.MapGet("/api/sar/{id:guid}", (Guid id) => images.Find(id) is { } job
            ? Results.Ok(new
            {
                state = job.State,
                message = job.Message,
                done = job.Done,
                credits = job.Result?.Credits,
                notices = job.Result?.Notices,
            })
            : Gone());

        app.MapGet("/api/sar/{id:guid}/image", (Guid id) => images.Find(id)?.Result is { } result
            ? Results.Bytes(result.Image, "image/png")
            : Gone());

        app.MapGet("/api/sar/{id:guid}/map", (Guid id) => images.Find(id)?.Result is { } result
            ? Results.Text(result.Map, "image/svg+xml", System.Text.Encoding.UTF8)
            : Gone());

        app.MapDelete("/api/sar/{id:guid}", (Guid id) =>
        {
            if (images.Find(id) is not { } job)
            {
                return Gone();
            }

            job.Cancel.Cancel();
            return Results.NoContent();
        });

        app.MapGet("/api/ppi", async (string? time, CancellationToken ct) =>
        {
            MapFiles.Loaded loaded = data.Require();
            DateTimeOffset at = Time(time);
            // The radar counts range along the line of sight; this much reaches the wanted distance on the ground.
            var aircraft = loaded.World.GetState(Aircraft, at).Position;
            double height = aircraft.HeightMetres;
            double range = Math.Sqrt((PpiGroundRadiusMetres * PpiGroundRadiusMetres) + (height * height));
            SpokeSet spokes = await loaded.Ppi.ScanAsync(
                new PpiRequest
                {
                    PlatformId = Aircraft,
                    Time = at,
                    Scan = PpiRequest.TallBeam(0, 360, 1, 0, range),
                    BlockLengthMetres = 30,
                },
                ct);
            return new
            {
                product = spokes,
                groundRadiusMetres = PpiGroundRadiusMetres,
                heightAboveGroundMetres = height - await GroundHeightAsync(
                    loaded.Elevation, aircraft.LatitudeDegrees, aircraft.LongitudeDegrees, ct),
                credits = spokes.Info.Credits.ToDisplayText(),
            };
        });

        app.MapGet("/api/weather", async (string? time, CancellationToken ct) =>
        {
            SpokeSet spokes = await scene.Weather.ScanAsync(
                new WeatherRequest
                {
                    PlatformId = Aircraft,
                    Time = Time(time),
                    Scan = Scan.Create(new Sector(0, 360, -3, 6, 0, RangeMetres), 3),
                    BlockLengthMetres = 1_000,
                },
                ct);
            return new { product = spokes, credits = spokes.Info.Credits.ToDisplayText() };
        });

        return app;
    }

    private static MtiRequest Request(TargetType type, DateTimeOffset time) => new()
    {
        PlatformId = Aircraft,
        Time = time,
        Type = type,
        Scan = Scan.Create(
            new Sector(0, 360, 0, 180, 0, type == TargetType.Air ? RangeMetres : SurfaceRangeMetres), 2),
    };

    // Opens the map data and asks once for ground targets and ships, so that the first view comes faster.
    private static async Task PrepareAsync(MapFiles data, Example scene, ILogger logger, CancellationToken ct)
    {
        await data.LoadAsync(scene.CreateWorld, ct);
        if (data.State != DataState.Ready)
        {
            return;
        }

        foreach (TargetType type in new[] { TargetType.Ground, TargetType.Maritime })
        {
            try
            {
                await data.Require().Mti.ScanAsync(Request(type, Example.Start), ct);
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogInformation("The first {Type} targets are not ready yet: {Reason}", type, error.Message);
            }
        }
    }

    private static bool Large(System.Collections.Immutable.ImmutableArray<GeoPoint> ring) =>
        ring.Length > 2
        && (ring.Max(p => p.LatitudeDegrees) - ring.Min(p => p.LatitudeDegrees) > 0.005
            || ring.Max(p => p.LongitudeDegrees) - ring.Min(p => p.LongitudeDegrees) > 0.007);

    private static IResult Gone() =>
        Results.NotFound(new { message = "This radar image is not kept any more. Please make it again." });

    private static GeoPoint ParsePlace(string text)
    {
        string[] parts = text.Split(',');
        return parts.Length == 2
            && double.TryParse(parts[0], CultureInfo.InvariantCulture, out double latitude)
            && double.TryParse(parts[1], CultureInfo.InvariantCulture, out double longitude)
            ? new GeoPoint(latitude, longitude)
            : throw new InvalidRequestException("place", "latitude,longitude is expected, such as 47.65,9.48.");
    }

    // The simulated world of the demo. "traffic" is the number of ground vehicles for each square kilometre.
    internal static WorldOptions WorldSettings(string? traffic)
    {
        var usual = new WorldOptions { Seed = 1 };
        if (string.IsNullOrEmpty(traffic))
        {
            return usual;
        }

        return double.TryParse(traffic, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            && value is >= 0 and <= MostTraffic
            ? usual with { GroundTargetsPerSquareKilometre = value }
            : throw new InvalidRequestException(
                "traffic", $"--traffic takes the ground vehicles for each square kilometre, a number from 0 to {MostTraffic}, such as 0.5.");
    }

    private const int MostTraffic = 5;

    // Whether a graphics card is to trace the rays of radar images.
    private static bool WantsCard(string? text) => string.IsNullOrEmpty(text)
        ? false
        : bool.TryParse(text, out bool wanted)
            ? wanted
            : throw new InvalidRequestException("graphics-card", "--graphics-card takes true or false.");

    private static DateTimeOffset Time(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Example.Start;
        }

        return DateTimeOffset.TryParse(
            text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out DateTimeOffset time)
            ? time
            : throw new InvalidRequestException("time", "a time such as 2026-06-01T12:00:00Z is expected.");
    }

    // What the person at the page reads; 503 only where asking again can help.
    private static (int Status, string Message) Explain(Exception error) => error switch
    {
        InvalidRequestException => (StatusCodes.Status400BadRequest, error.Message),
        RequestTooLargeException => (StatusCodes.Status413PayloadTooLarge, error.Message),
        DataUnavailableException { MayRetry: true } => (StatusCodes.Status503ServiceUnavailable, error.Message),
        DataUnavailableException => (StatusCodes.Status404NotFound, error.Message),
        _ => (StatusCodes.Status500InternalServerError, "Something went wrong. The program's console says more."),
    };

    // The terrain at one point, from the first source that has it; zero, the sea level, if none has.
    internal static async Task<double> GroundHeightAsync(
        IReadOnlyList<IElevationSource> sources, double latitude, double longitude, CancellationToken ct)
    {
        var around = new GeoBounds(latitude - 0.0005, longitude - 0.0005, latitude + 0.0005, longitude + 0.0005);
        foreach (IElevationSource source in sources)
        {
            ElevationGrid grid = await source.GetElevationAsync(around, source.Descriptor.NativeSpacingMetres, ct);
            float[] known = [.. grid.Heights.ToArray().Where(float.IsFinite)];
            if (known.Length > 0)
            {
                return known.Average();
            }
        }

        return 0;
    }

    // The ready example: one radar aircraft on a racetrack, and weather that has rain there when it starts.
    private sealed class Example
    {
        public static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

        private readonly WorldOptions _settings;

        public Example(GeoPoint place, WorldOptions settings)
        {
            (Place, _settings) = (place, settings);
            Trajectory = new RacetrackTrajectory(
                new GeoPoint(Place.LatitudeDegrees, Place.LongitudeDegrees), 8_000, 200, 90, 20_000, 5_000, Start);
            World = CreateWorld(null);
            Mti = new MtiRadar(World, World);
            var above = new GeoPosition(
                Place.LatitudeDegrees, Place.LongitudeDegrees, 1_500, VerticalReference.MeanSeaLevel);
            ulong rain = (ulong)Enumerable.Range(0, 10_000).FirstOrDefault(seed =>
                new WeatherField(new WeatherFieldOptions { Seed = (ulong)seed }).IntensityAt(above, Start) > 0.05f);
            Weather = new WeatherRadar(new WeatherField(new WeatherFieldOptions { Seed = rain }), World);
        }

        public GeoPoint Place { get; }

        // The same seed and the same aircraft, with or without a map.
        public RadarWorld CreateWorld(IMapSource? map)
        {
            var world = new RadarWorld(_settings, map);
            world.AddOrUpdate(new RadarPlatform(Aircraft, Trajectory, RangeMetres));
            return world;
        }

        public RadarWorld World { get; }

        public RacetrackTrajectory Trajectory { get; }

        public MtiRadar Mti { get; }

        public WeatherRadar Weather { get; }
    }
}
