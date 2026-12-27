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

        // A full circle out to 150 km, with a beam of 2 x 2 degrees. Elevation 0 is level; up counts positive.
        Scan scan = Scan.Create(new Sector(
            CentreAzimuthDegrees: 0, AzimuthOpeningDegrees: 360,
            CentreElevationDegrees: 0, ElevationOpeningDegrees: 2,
            MinimumRangeMetres: 0, MaximumRangeMetres: 150_000), 2);
        var weather = new WeatherRadar(new WeatherField(new WeatherFieldOptions { Seed = 1 }));
        SpokeSet spokes = await weather.ScanAsync(
            new WeatherRequest { Radar = radar, Scan = scan, BlockLengthMetres = 500 });

        // How many blocks have rain, and the strongest value.
        int wet = 0;
        int strongest = 0;
        foreach (Spoke spoke in spokes.Spokes)
        {
            foreach (ushort value in spoke.Blocks.ToArray())
            {
                if (value > 0)
                {
                    wet++;
                    strongest = Math.Max(strongest, value);
                }
            }
        }

        Console.WriteLine($"{wet} blocks with rain; the strongest value is {strongest}");
        #endregion

        return (spokes, wet);
    }
}
