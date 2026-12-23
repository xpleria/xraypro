using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.Weather;
using Xpleria.Xraypro.World;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

internal static class WebWithoutData
{
    public static async Task RunAsync(string[] args)
    {
        #region example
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
        #endregion
    }
}
