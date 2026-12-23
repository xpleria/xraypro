using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Rules;

namespace Xpleria.Xraypro.Geo.Tests.Rules;

// Areas are squares with their south-west corner at 48 N, 9 E. Places are shares of the side, east and north.
public sealed class MapCoverageTests
{
    private const double MetresPerDegree = 111_320;

    private static GeoBounds Square(double side)
    {
        double north = side / MetresPerDegree;
        return new(48, 9, 48 + north, 9 + (north / Math.Cos((48 + (north / 2)) * Math.PI / 180)));
    }

    private static ImmutableArray<GeoPoint> Box(GeoBounds b, double west, double south, double east, double north)
    {
        GeoPoint At(double x, double y) => new(
            b.SouthDegrees + (y * (b.NorthDegrees - b.SouthDegrees)), b.WestDegrees + (x * (b.EastDegrees - b.WestDegrees)));
        return [At(west, south), At(east, south), At(east, north), At(west, north)];
    }

    private static MapData Land(ImmutableArray<GeoPoint> outline) => new()
    {
        Areas = [new() { Id = new("land"), Kind = MapAreaKind.LandCover, Class = SurfaceClass.Vegetation, Area = new() { Outer = outline } }],
    };

    private static string? Text(GeoBounds bounds, params MapData[] maps) =>
        MapCoverage.Describe(bounds, bounds.Contains, maps)?.Text;

    [Fact]
    public void AMapThatEndsInTheMiddleIsSaid()
    {
        GeoBounds bounds = Square(20_000);
        Assert.Equal(
            "At least 50 % of the area has no map data; it is treated as open land.",
            Text(bounds, Land(Box(bounds, 0, 0, 0.5, 1))));
    }

    [Fact]
    public void ACompleteMapSaysNothing()
    {
        GeoBounds bounds = Square(20_000);
        Assert.Null(Text(bounds, Land(Box(bounds, -0.1, -0.1, 1.1, 1.1))));
    }

    [Fact]
    public void ALakeAcrossTheEdgeCountsAsMapData()
    {
        GeoBounds bounds = Square(20_000);
        MapData lake = new()
        {
            Water = [new WaterBody(new("lake"), WaterKind.Standing, Box(bounds, 0.5, -0.1, 1.1, 1.1))],
        };
        Assert.Null(Text(bounds, Land(Box(bounds, 0, 0, 0.5, 1)), lake));
    }

    [Fact]
    public void ASmallerAreaIsNotChecked()
    {
        GeoBounds bounds = Square(17_000);
        Assert.Null(Text(bounds, Land(Box(bounds, 0, 0, 0.5, 1))));
    }
}
