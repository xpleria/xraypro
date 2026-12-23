using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Mti.Tests;

/// <summary>Heights far from the radar, where the Earth has fallen away from the radar's horizontal plane.</summary>
public sealed class HeightTests
{
    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static PlatformState Radar(double height, double? region = null) =>
        new(new GeoPosition(48, 9, height, VerticalReference.MeanSeaLevel), default(Velocity), 90, Noon) { RegionRadiusMetres = region };

    private static async Task<MtiScan> FalsePlots(TargetType type, PlatformState radar, Sector sector, double mean = 1_000) =>
        await new MtiRadar(new Nothing(), options: new MtiOptions { FalseAlarmsPerScan = mean }).ScanAsync(
            new MtiRequest { Type = type, Radar = radar, Scan = Scan.Create(sector, 2) }, TestContext.Current.CancellationToken);

    private sealed class Nothing : ITargetSource
    {
        public IReadOnlyList<SeedUse> Seeds => [];

        public ValueTask<SourceResult<Target>> GetTargetsAsync(TargetQuery query, CancellationToken ct) =>
            ValueTask.FromResult(new SourceResult<Target>([], new CreditSet([]), []));
    }

    // A region of 100 km from 10 km up ends at a slant range of 100,576 m; on a flat Earth it would be 100,499 m.
    [Fact]
    public async Task TheRangeEndsAtTheRegionsEdge()
    {
        PlatformState radar = Radar(10_000, region: 100_000);
        MtiScan scan = await FalsePlots(TargetType.Ground, radar, new Sector(0, 360, 0, 180, 100_520, 110_000));
        Assert.InRange(scan.Plots.Max(plot => plot.SlantRangeMetres), 100_570, 100_580);

        // Not refused: a target high above the radar can be in the region and farther away.
        Assert.Empty((await FalsePlots(TargetType.Ground, radar, new Sector(0, 360, 0, 180, 100_585, 110_000))).Plots);
    }

    [Theory]
    [InlineData(TargetType.Ground, 3_000, 0, 0)]
    [InlineData(TargetType.Ground, 12_000, 0, 0)]
    [InlineData(TargetType.Maritime, 3_000, 0, 0)]
    [InlineData(TargetType.Maritime, 12_000, 0, 0)]
    [InlineData(TargetType.Air, 3_000, 2_000, 11_000)]
    [InlineData(TargetType.Air, 12_000, 2_000, 11_000)]
    public async Task FalsePlotsHaveTheirHeightAtEveryRange(TargetType type, double radar, double lowest, double highest)
    {
        MtiScan scan = await FalsePlots(type, Radar(radar), new Sector(0, 360, 0, 180, 15_000, 1_000_000));

        Assert.Equal(1_000, scan.Plots.Count);
        Assert.All(scan.Plots, plot => Assert.InRange(plot.Position.HeightMetres, lowest - 0.02, highest + 0.02));

        // Every range has some, and in the air the heights are spread at every range.
        foreach (IGrouping<int, Plot> part in scan.Plots.GroupBy(plot => (int)(plot.SlantRangeMetres / 200_000)))
        {
            Assert.InRange(part.Count(), 150, 250);
            double spread = part.Max(plot => plot.Position.HeightMetres) - part.Min(plot => plot.Position.HeightMetres);
            Assert.True(spread >= 0.9 * (highest - lowest), $"{part.Key}: {spread} m");
        }

        // The angles and the range lead to the same place.
        var frame = new LocalFrame(Radar(radar).Position);
        Assert.All(scan.Plots, plot =>
        {
            PolarPoint seen = PolarPoint.Between(default, frame.ToLocal(plot.Position));
            Assert.Equal(plot.SlantRangeMetres, seen.RangeMetres, 0.001);
            Assert.Equal(plot.ElevationDegrees, seen.ElevationDegrees, 1e-6);
        });
    }

    // Nearer than its own height above the ground, the radar has no ground: nothing takes the place of such a plot.
    [Theory]
    [InlineData(TargetType.Ground, 12_000)]
    [InlineData(TargetType.Maritime, 12_000)]
    [InlineData(TargetType.Air, 1_000)]
    public async Task ARangeWithoutAPlaceAtTheHeightHasNoFalsePlot(TargetType type, double nearest)
    {
        Assert.Empty((await FalsePlots(type, Radar(12_000), new Sector(0, 360, 0, 180, 0, nearest - 1))).Plots);

        MtiScan scan = await FalsePlots(type, Radar(12_000), new Sector(0, 360, 0, 180, 0, 24_000));
        Assert.InRange(scan.Plots.Count, 400, 900);
        Assert.All(scan.Plots, plot => Assert.True(plot.SlantRangeMetres >= nearest - 0.02));
        Assert.All(scan.Plots, plot => Assert.InRange(plot.Position.HeightMetres, -0.02, 11_000.02));
    }

    // From 5 km the first tenth of a scan to 50 km has no ground.
    [Fact]
    public async Task AScanFromTheRadarOnHasFewerFalsePlotsThanTheMean()
    {
        MtiScan scan = await FalsePlots(TargetType.Ground, Radar(5_000), new Sector(90, 30, 0, 180, 0, 50_000), 200);
        Assert.InRange(scan.Plots.Count, 165, 195);
        Assert.All(scan.Plots, plot => Assert.True(plot.SlantRangeMetres >= 4_999.98));
    }

    [Fact]
    public async Task AFalsePlotOutsideTheScannedElevationsOrTheRegionIsLeftOut()
    {
        // From 9 km the ground is seen 10 to 4 degrees below the horizontal at 53 to 157 km (sphere of 6,371 km), which
        // is 26 % of the ranges.
        MtiScan low = await FalsePlots(TargetType.Ground, Radar(9_000), new Sector(0, 360, -7, 6, 0, 400_000));
        Assert.InRange(low.Plots.Count, 210, 310);
        Assert.All(low.Plots, plot => Assert.InRange(plot.ElevationDegrees, -10, -4));
        Assert.All(low.Plots, plot => Assert.InRange(plot.SlantRangeMetres, 52_000, 158_000));

        Assert.Empty((await FalsePlots(TargetType.Ground, Radar(9_000), new Sector(0, 360, 10, 20, 0, 400_000))).Plots);

        // The range ends at the region's edge on a sphere. To the north of the equator the real Earth is more curved, so
        // the edge is some metres nearer there.
        PlatformState bounded = Radar(9_000, region: 1_000_000) with
        {
            Position = new GeoPosition(0, 9, 9_000, VerticalReference.MeanSeaLevel),
        };
        GeoPoint border = Geodesy.From(new GeoPoint(0, 9), 0, 1_000_000).Point;
        double edge = PolarPoint.Between(default, new LocalFrame(bounded.Position).ToLocal(new GeoPosition(
            border.LatitudeDegrees, border.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel))).RangeMetres;
        MtiScan near = await FalsePlots(TargetType.Ground, bounded, new Sector(0, 2, 0, 180, edge - 20, 1_100_000));
        Assert.InRange(near.Plots.Count, 500, 950);
        Assert.All(near.Plots, plot => Assert.True(bounded.IsInRegion(plot.Position.Point)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(48)]
    [InlineData(70)]
    public void HeightsAlongALineAreThoseOfTheFrame(double latitude)
    {
        var frame = new LocalFrame(new GeoPosition(latitude, 9, 0, VerticalReference.MeanSeaLevel));
        double worst = 0;
        foreach (double length in new[] { 1_000.0, 100_000, 300_000, 1_000_000 })
        {
            for (int direction = 0; direction < 360; direction += 30)
            {
                (double sin, double cos) = Math.SinCos(direction * Math.PI / 180);
                var levels = new TerrainMask.LineLevels(frame, 0, 0, length * sin, length * cos);
                for (double share = 0; share <= 1; share += 0.01)
                {
                    (double east, double north) = (share * length * sin, share * length * cos);
                    foreach (double height in new[] { 0.0, 1_000, 9_000 })
                    {
                        double up = height - frame.ToGeographic(new LocalPoint(east, north, 0)).HeightMetres;
                        double expected = frame.ToGeographic(new LocalPoint(east, north, up)).HeightMetres;
                        worst = Math.Max(worst, Math.Abs(levels.AboveSea(share, up) - expected));
                    }
                }
            }
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"at most {worst} m");
        Assert.True(worst < 1, $"{worst} m");
    }

    // The line from 10 km to 12 km over 800 km is 4,437 m high at 600 km, over an Earth of 4/3 of its radius, and rises by
    // 26 m on the next kilometre. The mountain is 2 km long and has one height above sea level.
    [Theory]
    [InlineData(-40, true)]
    [InlineData(40, false)]
    public void AMountainFarAwayHidesFromItsRealHeight(double above, bool seen)
    {
        var frame = new LocalFrame(new GeoPosition(48, 9, 0, VerticalReference.MeanSeaLevel));
        GeoPoint At(double distance) => Geodesy.From(new GeoPoint(48, 9), 0, distance).Point;
        double top = 10_000 + (0.75 * 2_000) - (600e3 * 200e3 / (2 * 6_371e3 * 4 / 3)) + above;
        LocalPoint mountain = frame.ToLocal(Position(At(600_000), top));
        var layout = new TerrainLayout(-1_000, -1_000, 500, 5, 1_620);
        var builder = new TerrainGridBuilder(layout, new VerticalDatum("test"));
        for (int row = 0; row < layout.Rows; row++)
        {
            double north = -1_000 + (row * 500.0);
            double height = Math.Abs(north - mountain.NorthMetres) <= 1_000 ? top : 0;
            double up = -frame.ToGeographic(new LocalPoint(0, north, 0)).HeightMetres;
            for (int i = 0; i < 5; i++)
            {
                up += height - frame.ToGeographic(new LocalPoint(0, north, up)).HeightMetres;
            }

            for (int column = 0; column < layout.Columns; column++)
            {
                builder.Set(column, row, (float)up);
            }
        }

        var mask = new TerrainMask(new TerrainResult(
            frame, builder.ToGround(), new TerrainOrigin("test", "1", null), CreditSet.None, []));

        Assert.Equal(seen, mask.Sees(Position(new GeoPoint(48, 9), 10_000), Position(At(800_000), 12_000), 0));
        Assert.False(mask.HasGaps);

        static GeoPosition Position(GeoPoint point, double height) =>
            new(point.LatitudeDegrees, point.LongitudeDegrees, height, VerticalReference.MeanSeaLevel);
    }
}
