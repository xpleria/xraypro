using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.World;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

internal static class MtiExample
{
    public static async Task<MtiScan> RunAsync()
    {
        #region example
        var start = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var world = new RadarWorld(new WorldOptions { Seed = 1 });
        world.AddOrUpdate(new RadarPlatform(
            "radar-1",
            new RacetrackTrajectory(new GeoPoint(47.6, 9.4), 8000, 150, 90, 60_000, 10_000, start),
            RegionRadiusMetres: 200_000));

        // The world gives both the targets and the radar aircraft.
        var radar = new MtiRadar(world, world);
        MtiScan result = await radar.ScanAsync(new MtiRequest
        {
            PlatformId = "radar-1",
            Type = TargetType.Air,
            Scan = Scan.Create(new Sector(0, 360, 0, 60, 0, 200_000), 2),
            Time = start,
            MeasurementSeed = 7,
        });

        foreach (Plot plot in result.Plots)
        {
            Console.WriteLine($"{plot.AzimuthDegrees:0.0} degrees, {plot.SlantRangeMetres:0} m, {plot.LineOfSightSpeedMetresPerSecond:0} m/s");
        }
        #endregion

        return result;
    }
}
