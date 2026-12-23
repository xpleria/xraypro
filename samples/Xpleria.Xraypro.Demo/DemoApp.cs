using System.Globalization;
using System.Text.Json.Serialization;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.Weather;
using Xpleria.Xraypro.World;

namespace Xpleria.Xraypro.Demo;

/// <summary>The web backend: one page and the requests it makes.</summary>
public static class DemoApp
{
    private const string Aircraft = "radar-1";
    private const double RangeMetres = 100_000;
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
        WebApplication app = builder.Build();
        var scene = new Example();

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
            missing = new[] { "No map data: radar images, ground and sea targets need a map and are not shown." },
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
            if (type is not null and not "air")
            {
                throw new InvalidRequestException(nameof(type), "only air is possible without a map.");
            }

            MtiScan scan = await scene.Mti.ScanAsync(
                new MtiRequest
                {
                    PlatformId = Aircraft,
                    Time = Time(time),
                    Type = TargetType.Air,
                    Scan = Scan.Create(new Sector(0, 360, 0, 180, 0, RangeMetres), 2),
                },
                ct);
            return new { product = scan, credits = scan.Info.Credits.ToDisplayText() };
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

    // The ready example: one radar aircraft on a racetrack, and weather that has rain there when it starts.
    private sealed class Example
    {
        public static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

        public Example()
        {
            World = new RadarWorld(new WorldOptions { Seed = 1 });
            Trajectory = new RacetrackTrajectory(
                new GeoPoint(Place.LatitudeDegrees, Place.LongitudeDegrees), 8_000, 200, 90, 20_000, 5_000, Start);
            World.AddOrUpdate(new RadarPlatform(Aircraft, Trajectory, RangeMetres));
            Mti = new MtiRadar(World, World);
            var above = new GeoPosition(
                Place.LatitudeDegrees, Place.LongitudeDegrees, 1_500, VerticalReference.MeanSeaLevel);
            ulong rain = (ulong)Enumerable.Range(0, 10_000).FirstOrDefault(seed =>
                new WeatherField(new WeatherFieldOptions { Seed = (ulong)seed }).IntensityAt(above, Start) > 0.05f);
            Weather = new WeatherRadar(new WeatherField(new WeatherFieldOptions { Seed = rain }), World);
        }

        public GeoPoint Place { get; } = new(47.65, 9.48);

        public RadarWorld World { get; }

        public RacetrackTrajectory Trajectory { get; }

        public MtiRadar Mti { get; }

        public WeatherRadar Weather { get; }
    }
}
