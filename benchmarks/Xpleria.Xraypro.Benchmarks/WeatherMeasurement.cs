using System.Diagnostics;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Weather;

namespace Xpleria.Xraypro.Benchmarks;

/// <summary>
/// Time of a full circle of weather: beam 1 degree, 100 km, blocks of 250 m, the built-in field. The first scan of the
/// process also holds the start-up of .NET and fills the field's cache of storm cells.
/// </summary>
internal static class WeatherMeasurement
{
    public static async Task RunAsync()
    {
        var radar = new PlatformState(
            new GeoPosition(50, 9, 3000, VerticalReference.MeanSeaLevel), null, null,
            new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var weather = new WeatherRadar(new WeatherField(new WeatherFieldOptions { Seed = 7 }));
        var request = new WeatherRequest
        {
            Radar = radar, Scan = Scan.Create(new Sector(0, 360, 0, 1, 0, 100_000), 1), BlockLengthMetres = 250,
        };

        Console.WriteLine(FormattableString.Invariant(
            $"{Environment.ProcessorCount} logical processors, .NET {Environment.Version}"));
        Console.WriteLine("scan,total_ms,blocks,blocks_with_echo");
        for (int scan = 1; scan <= 6; scan++)
        {
            long start = Stopwatch.GetTimestamp();
            SpokeSet set = await weather.ScanAsync(request).ConfigureAwait(false);
            double milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            int blocks = set.Spokes.Sum(spoke => spoke.Blocks.Length);
            int echoes = set.Spokes.Sum(spoke => spoke.Blocks.ToArray().Count(value => value > 0));
            Console.WriteLine(FormattableString.Invariant($"{scan},{milliseconds:0.0},{blocks},{echoes}"));
        }
    }
}
