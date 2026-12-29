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
            new RacetrackTrajectory(
                centre: new GeoPoint(47.6, 9.4), heightMetres: 8000, speedMetresPerSecond: 150, legHeadingDegrees: 90,
                legLengthMetres: 60_000, turnRadiusMetres: 10_000, start: start),
            RegionRadiusMetres: 200_000));

        // The world gives both the targets and the radar aircraft.
        var radar = new MtiRadar(world, world);
        MtiScan result = await radar.ScanAsync(new MtiRequest
        {
            PlatformId = "radar-1",
            Type = TargetType.Air,
            // A full circle; in elevation from 30 degrees below the horizontal to 30 above it (up counts positive).
            Scan = Scan.Create(new Sector(
                CentreAzimuthDegrees: 0, AzimuthOpeningDegrees: 360,
                CentreElevationDegrees: 0, ElevationOpeningDegrees: 60,
                MinimumRangeMetres: 0, MaximumRangeMetres: 200_000), 2),
            Time = start,
            MeasurementSeed = 7,
        });

        foreach (Plot plot in result.Plots)
        {
            Console.WriteLine($"{plot.AzimuthDegrees:0.0} degrees, {plot.SlantRangeMetres:0} m, {plot.LineOfSightSpeedMetresPerSecond:0} m/s");
        }

        // The first few tracks: the targets themselves, where they really are at that time.
        foreach (Track track in result.Tracks.Take(5))
        {
            Console.WriteLine($"track {track.Number}: {track.Position.HeightMetres:0} m high, {track.GroundSpeedMetresPerSecond:0} m/s on course {track.CourseDegrees:0}");
        }
        #endregion

        return result;
    }
}
