using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Weather;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

internal static class WeatherExample
{
    public static async Task<(SpokeSet Spokes, int Wet)> RunAsync()
    {
        #region example
        var radar = new PlatformState(
            new GeoPosition(47.6, 9.4, 5000, VerticalReference.MeanSeaLevel),
            null, null, new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

        // A full circle, level, out to 150 km, with a beam of 2 x 2 degrees.
        Scan scan = Scan.Create(new Sector(0, 360, 0, 2, 0, 150_000), 2);
        var weather = new WeatherRadar(new WeatherField(new WeatherFieldOptions { Seed = 1 }));
        SpokeSet spokes = await weather.ScanAsync(
            new WeatherRequest { Radar = radar, Scan = scan, BlockLengthMetres = 500 });

        // Every block with rain: direction, distance of its near edge, and value.
        int wet = 0;
        foreach (Spoke spoke in spokes.Spokes)
        {
            for (int i = 0; i < spoke.Blocks.Length; i++)
            {
                if (spoke.Blocks.Span[i] > 0)
                {
                    wet++;
                    double range = spoke.StartRangeMetres + (i * spoke.BlockLengthMetres);
                    Console.WriteLine($"{spoke.AzimuthDegrees:0} degrees, {range:0} m: {spoke.Blocks.Span[i]}");
                }
            }
        }
        #endregion

        return (spokes, wet);
    }
}
