using System.Globalization;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.Ppi;
using Xpleria.Xraypro.Weather;

namespace Xpleria.Xraypro.Guide.Tests;

/// <summary>The elevation that each product takes if a request names none.</summary>
public sealed class ScanDefaultsTests
{
    private static readonly Dictionary<string, ScanDefaults> Products = new()
    {
        ["WeatherRadar"] = WeatherRadar.Defaults, ["MtiRadar"] = MtiRadar.Defaults, ["PpiRadar"] = PpiRadar.Defaults,
    };

    private static Resolved<Scan> Resolve(ScanDefaults defaults, double beam = 3, double? opening = null) =>
        RequestConvention.Default.ToScan(
            new ScanInputs
            {
                CentreDirectionDegrees = 90, DirectionReference = DirectionReference.TrueNorth, SectorAngleDegrees = 360,
                SectorBeamWidthDegrees = beam, MaximumRangeMetres = 20_000, ElevationOpeningDegrees = opening,
            },
            defaults,
            new PlatformState(
                new GeoPosition(50, 9, 3000, VerticalReference.MeanSeaLevel), null, null, DateTimeOffset.UnixEpoch));

    // The values of the design. A null opening is the beam width.
    [Theory]
    [InlineData("WeatherRadar", 0, null)]
    [InlineData("MtiRadar", 0, 180.0)]
    [InlineData("PpiRadar", -40, 100.0)]
    public void EachProductHasItsElevationAndTheGuideNamesIt(string product, double centre, double? opening)
    {
        Assert.Equal(new ScanDefaults(centre, opening), Products[product]);

        string page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Pages", "docs", "06-user-guide", "10-core.md"));
        string line = Assert.Single(page.Split('\n'), l => l.StartsWith($"| `{product}.Defaults`", StringComparison.Ordinal));
        string[] cells = [.. line.Split('|', StringSplitOptions.TrimEntries)];
        static string Degrees(double value) => value.ToString(CultureInfo.InvariantCulture) + " degrees";
        Assert.Equal(Degrees(centre), cells[2]);
        Assert.Equal(opening is double given ? Degrees(given) : "the beam width", cells[3]);
    }

    [Theory]
    [InlineData("WeatherRadar", 0, 3)]
    [InlineData("MtiRadar", 0, 180)]
    [InlineData("PpiRadar", -40, 100)]
    public void ARequestWithoutElevationTakesThemAndSaysSo(string product, double centre, double opening)
    {
        Resolved<Scan> scan = Resolve(Products[product]);
        Assert.Equal((centre, opening), (scan.Value.Sector.CentreElevationDegrees, scan.Value.Sector.ElevationOpeningDegrees));
        Assert.Contains(scan.Notices, n => n.Code == "input.defaulted");

        // What the request names counts.
        Assert.Equal(20, Resolve(Products[product], opening: 20).Value.Sector.ElevationOpeningDegrees);
    }

    [Theory]
    [InlineData(3, 3)]
    [InlineData(25, 25)]
    [InlineData(200, 180)]
    public void TheOpeningOfTheWeatherIsTheBeamWidthUpToAHalfCircle(double beam, double opening) =>
        Assert.Equal(opening, Resolve(WeatherRadar.Defaults, beam).Value.Sector.ElevationOpeningDegrees);

    [Fact]
    public void TheTallBeamOfThePpiHasTheSameElevation() =>
        Assert.Equal(PpiRequest.TallBeam(90, 360, 3, 0, 20_000).Sector, Resolve(PpiRadar.Defaults).Value.Sector);
}
