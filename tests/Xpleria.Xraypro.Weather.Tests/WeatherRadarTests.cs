using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Weather.Tests;

public sealed class WeatherRadarTests
{
    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static PlatformState Radar(double height = 3_000, double? region = null) =>
        new(new GeoPosition(48, 9, height, VerticalReference.MeanSeaLevel), null, null, Noon)
        {
            RegionRadiusMetres = region,
        };

    private static Scan Scan(
        double opening = 40, double beam = 3, double maximum = 10_000, double elevation = 0, double? height = null) =>
        Core.Scan.Create(new Sector(90, opening, elevation, height ?? beam, 0, maximum), beam);

    private static ValueTask<SpokeSet> Ask(
        IWeatherField field, Scan scan, PlatformState? radar = null, double? length = 500) =>
        new WeatherRadar(field).ScanAsync(
            new WeatherRequest { Radar = radar ?? Radar(), Scan = scan, BlockLengthMetres = length },
            TestContext.Current.CancellationToken);

    // A region of 100 km from 10 km up ends at a slant range of 100,576 m; on a flat Earth it would be 100,499 m.
    [Fact]
    public async Task ABeamPointingDownEndsAtTheRegionsEdge()
    {
        Scan From(double nearest) => Core.Scan.Create(new Sector(90, 1, -5, 1, nearest, 110_000), 1);
        SpokeSet set = await Ask(new Field((_, _) => 1f), From(100_520), Radar(10_000, 100_000), 10);
        Assert.InRange(set.Spokes[0].Blocks.Length, 5, 6);
        await Assert.ThrowsAsync<InvalidRequestException>(
            async () => await Ask(new Field((_, _) => 1f), From(100_585), Radar(10_000, 100_000), 10));
    }

    // A region of 300 km around a radar at 1,000 m, blocks of 100 m from 299 km. Where the samples leave the region,
    // calculated on the ellipsoid apart from the library: the highest one at 0 degrees 300,268 m, at -0.1 degrees
    // 300,243 m, at 2.1 degrees 300,988 m. A block counts if half of its six samples are inside.
    [Theory]
    [InlineData(-0.1, 13, 12)]
    [InlineData(-0.2, 13, 12)]
    [InlineData(2.0, 20, 20)]
    public async Task AFarScanKeepsItsLastBlocksInsideTheRegion(double elevation, int blocks, int valid)
    {
        SpokeSet set = await Ask(new Field((_, _) => 1f), Far(elevation, 320_000), Radar(1_000, 300_000), 100);

        Spoke spoke = set.Spokes[0];
        Assert.Equal(blocks, spoke.Blocks.Length);
        for (int i = 0; i < blocks; i++)
        {
            Assert.Equal(i < valid ? BlockState.Valid : BlockState.OutsideCoverage, spoke.States?.Span[i] ?? BlockState.Valid);
            Assert.Equal(i < valid ? 1023 : 0, spoke.Blocks.Span[i]);
        }
    }

    // The blocks up to 299.9 km are those of a scan that ends there and is not cut.
    [Theory]
    [InlineData(-0.1)]
    [InlineData(-0.2)]
    [InlineData(2.0)]
    public async Task TheEndOfTheRangeDoesNotChangeTheBlocksBeforeIt(double elevation)
    {
        var field = new Field((at, frame) => (float)(0.5 + (0.4 * Math.Sin(Range(frame, at) / 150))));
        ReadOnlyMemory<ushort> cut = (await Ask(field, Far(elevation, 320_000), Radar(1_000, 300_000), 100)).Spokes[0].Blocks;
        ReadOnlyMemory<ushort> near = (await Ask(field, Far(elevation, 299_900), Radar(1_000, 300_000), 100)).Spokes[0].Blocks;

        Assert.Equal(9, near.Length);
        Assert.Equal(near.ToArray(), cut[..9].ToArray());
        Assert.True(near.ToArray().Distinct().Count() > 1);
    }

    private static Scan Far(double elevation, double maximum) =>
        Core.Scan.Create(new Sector(90, 0.3, elevation, 0.3, 299_000, maximum), 0.3);

    [Fact]
    public async Task AUniformCellGivesTheSameValueInEveryBlock()
    {
        SpokeSet set = await Ask(new Field((_, _) => 0.5f), Scan());

        // 40 degrees with a beam of 3 degrees: 14 spokes (page 60); 0.5 of 1023, rounded.
        Assert.Equal(14, set.Spokes.Length);
        Assert.Equal(40.0 / 14, set.SpokeSpacingDegrees, 1e-12);
        Assert.Equal(SpokeQuantity.PrecipitationIntensity, set.Quantity);
        Assert.All(set.Spokes, spoke =>
        {
            Assert.Equal(3, spoke.AzimuthOpeningDegrees);
            Assert.Equal(20, spoke.Blocks.Length);
            Assert.Null(spoke.States);
            Assert.All(spoke.Blocks.ToArray(), value => Assert.Equal(512, value));
        });
    }

    [Fact]
    public async Task AWiderElevationOpeningGivesRowsFromLowToHigh()
    {
        SpokeSet set = await Ask(new Field((_, _) => 1f), Scan(opening: 3, height: 10));

        // 10 degrees with a beam of 3 degrees: 4 rows of 2.5 degrees.
        Assert.Equal([-3.75, -1.25, 1.25, 3.75], set.Spokes.Select(spoke => spoke.ElevationDegrees));
        Assert.All(set.Spokes, spoke => Assert.Equal(1023, spoke.Blocks.Span[0]));
    }

    [Fact]
    public async Task BlocksBelowTheSurfaceAreNotObserved()
    {
        // 30 degrees down from 1,000 m meets the surface at a slant range of about 2,000 m.
        SpokeSet set = await Ask(
            new Field((_, _) => 1f), Scan(opening: 1, beam: 1, maximum: 4_000, elevation: -30), Radar(1_000));

        BlockState[] states = set.Spokes[0].States!.Value.ToArray();
        Assert.All(states.Take(3), state => Assert.Equal(BlockState.Valid, state));
        Assert.All(states.Skip(5), state => Assert.Equal(BlockState.NotObserved, state));
        Assert.All(set.Spokes[0].Blocks.ToArray().Skip(5), value => Assert.Equal(0, value));
    }

    [Fact]
    public async Task ABlockWithHalfOfItsSamplesValidTakesTheirMean()
    {
        // One block of 1,000 m is sampled at 250 and at 750 m.
        SpokeSet half = await Ask(
            new Field((at, frame) => Range(frame, at) < 500 ? 0.2f : float.NaN), Scan(1, 1, 1_000), length: 1_000);
        SpokeSet none = await Ask(
            new Field((at, frame) => Range(frame, at) < 100 ? 0.2f : float.NaN), Scan(1, 1, 1_000), length: 1_000);

        Assert.Null(half.Spokes[0].States);
        Assert.Equal(205, half.Spokes[0].Blocks.Span[0]);
        Assert.Equal(BlockState.NotObserved, none.Spokes[0].States!.Value.Span[0]);
    }

    [Fact]
    public async Task AsManySamplesOutsideTheRegionAsUnseenCountAsOutside()
    {
        SpokeSet set = await Ask(
            new Field((_, _) => float.NaN), Scan(1, 1, 1_000), Radar(100, region: 500), length: 1_000);

        Assert.Equal(BlockState.OutsideCoverage, set.Spokes[0].States!.Value.Span[0]);
        Assert.Contains(set.Info.Notices, notice => notice.Code == "range.clipped-to-region");
    }

    [Theory]
    [InlineData(1, 1.0, 100_000, 4.0)] // 360 spokes leave 27,777 blocks each: 3.6 m, rounded up.
    [InlineData(0.05, 500.0, 100_000, null)] // 7,200 spokes: no block length helps.
    public async Task TooManyBlocksAreRefusedBeforeTheFieldIsAsked(double beam, double length, double maximum, double? fits)
    {
        var field = new Field((_, _) => throw new InvalidOperationException("asked"));

        RequestTooLargeException error = await Assert.ThrowsAsync<RequestTooLargeException>(
            async () => await Ask(field, Scan(360, beam, maximum), length: length));

        Assert.Equal(fits, error.FittingBlockLengthMetres);
        Assert.NotNull(error.FittingBeamWidthDegrees);
    }

    [Fact]
    public async Task ABeamPointingUpReachesTheRegionsEdge()
    {
        // 20 degrees up, a region of 20 km: the edge is at a slant range of 20,000 / cos 20 = 21,283 m.
        SpokeSet set = await Ask(
            new Field((_, _) => 1f), Scan(opening: 1, beam: 1, maximum: 60_000, elevation: 20), Radar(region: 20_000));

        Spoke spoke = set.Spokes[0];
        Assert.True(spoke.Blocks.Length >= 42, $"blocks {spoke.Blocks.Length}");
        Assert.All(spoke.Blocks.ToArray().Take(42), value => Assert.Equal(1023, value));
        Assert.All(
            (spoke.States?.ToArray() ?? []).Take(42), state => Assert.Equal(BlockState.Valid, state));
        Assert.Contains(set.Info.Notices, notice => notice.Code == "range.clipped-to-region");
    }

    [Fact]
    public async Task ARainCellEchoesOnlyWhereItIs()
    {
        // A cell of 1 km radius, 5 km east of the radar; 0.8 of 1023 is 818.
        var field = new Field((at, frame) =>
        {
            LocalPoint point = frame.ToLocal(at);
            return Math.Sqrt(((point.EastMetres - 5_000) * (point.EastMetres - 5_000))
                + (point.NorthMetres * point.NorthMetres)) < 1_000 ? 0.8f : 0f;
        });

        SpokeSet set = await Ask(field, Scan(beam: 1), length: 250);

        int inside = 0;
        foreach (Spoke spoke in set.Spokes)
        {
            Assert.Null(spoke.States);
            for (int block = 0; block < spoke.Blocks.Length; block++)
            {
                double range = 250 * (block + 0.5);
                (double sin, double cos) = Math.SinCos(spoke.AzimuthDegrees * Math.PI / 180);
                double east = (range * sin) - 5_000, north = range * cos;
                double away = Math.Sqrt((east * east) + (north * north));

                // Half a block and half a beam, about 200 m, decide at the rim.
                if (away > 1_200)
                {
                    Assert.Equal(0, spoke.Blocks.Span[block]);
                }
                else if (away < 800)
                {
                    Assert.Equal(818, spoke.Blocks.Span[block]);
                    inside++;
                }
            }
        }

        Assert.True(inside > 20, $"inside {inside}");
    }

    [Fact]
    public async Task AClearSkyIsZeroAndValid()
    {
        SpokeSet set = await Ask(new Field((_, _) => 0f), Scan());

        Assert.All(set.Spokes, spoke =>
        {
            Assert.Null(spoke.States);
            Assert.All(spoke.Blocks.ToArray(), value => Assert.Equal(0, value));
        });
    }

    [Theory]
    [InlineData(500, BlockState.Valid, 1023)] // Samples at 250 m inside and at 750 m outside.
    [InlineData(200, BlockState.OutsideCoverage, 0)] // Both outside.
    public async Task ABlockAtTheRegionsEdgeIsJudgedByItsSamples(double region, BlockState state, int value)
    {
        SpokeSet set = await Ask(
            new Field((_, _) => 1f), Scan(1, 1, 1_000), Radar(100, region), length: 1_000);

        Spoke spoke = set.Spokes[0];
        Assert.Equal(state, spoke.States?.Span[0] ?? BlockState.Valid);
        Assert.Equal(value, spoke.Blocks.Span[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAircraftIsFoundByItsIdentity(bool withTime)
    {
        DateTimeOffset now = Noon.AddHours(1), given = Noon.AddHours(2);
        var radar = new WeatherRadar(
            new Field((_, _) => 0f), new Platforms(), new WeatherRadarOptions { Clock = new At(now) });

        SpokeSet set = await radar.ScanAsync(
            new WeatherRequest
            {
                PlatformId = "one", Time = withTime ? given : null, Scan = Scan(), BlockLengthMetres = 500,
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(withTime ? given : now, set.Info.Time);
        Assert.Equal(set.Info.Time, set.Info.Radar!.Time);
        Assert.Equal("one", set.Info.Radar.PlatformId);
    }

    private sealed class Platforms : IPlatformSource
    {
        public PlatformState GetState(string platformId, DateTimeOffset time) =>
            Radar() with { PlatformId = platformId, Time = time };
    }

    private sealed class At(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task AMissingBlockLengthIsSaid()
    {
        SpokeSet set = await Ask(new Field((_, _) => 0f), Scan(), length: null);

        Assert.Equal(250, set.Spokes[0].BlockLengthMetres);
        Assert.Contains(set.Info.Notices, notice => notice.Code == "input.defaulted");
        Assert.Empty(set.Info.Seeds);
        await Assert.ThrowsAsync<InvalidRequestException>(async () => await Ask(new Field((_, _) => 0f), Scan(), length: 0));
    }

    [Fact]
    public async Task TheBuiltInWeatherRepeatsAndSaysItsSeed()
    {
        Scan scan = Scan(360, 5, 100_000);
        SpokeSet first = await Ask(Built(7), scan);
        SpokeSet again = await Ask(Built(7), scan);
        SpokeSet other = await Ask(Built(8), scan);

        Assert.Equal(new SeedUse("weather", 7), Assert.Single(first.Info.Seeds));
        Assert.Equal(Values(first), Values(again));
        Assert.NotEqual(Values(first), Values(other));
        Assert.All(Values(first), value => Assert.InRange(value, 0, 1023));
        Assert.Contains(Values(first), value => value > 0);

        static int[] Values(SpokeSet set) => [.. set.Spokes.SelectMany(spoke => spoke.Blocks.ToArray().Select(v => (int)v))];
    }

    [Fact]
    public void AStormCellDriftsWithTheWind()
    {
        WeatherField field = Built(7);
        var frame = new LocalFrame(new GeoPosition(48, 9, 0, VerticalReference.MeanSeaLevel));

        // At 5,000 m there is no rain area, only storm cells.
        (double East, double North) Strongest(double east, double north, double reach, double step, DateTimeOffset time)
        {
            var best = (Value: 0f, East: east, North: north);
            for (double y = north - reach; y <= north + reach; y += step)
            {
                for (double x = east - reach; x <= east + reach; x += step)
                {
                    GeoPoint point = frame.ToGeographic(new LocalPoint(x, y, 0)).Point;
                    float value = field.IntensityAt(
                        new GeoPosition(point.LatitudeDegrees, point.LongitudeDegrees, 5_000, VerticalReference.MeanSeaLevel), time);
                    best = value > best.Value ? (value, x, y) : best;
                }
            }

            Assert.True(best.Value > 0.1f, $"strongest {best.Value}");
            return (best.East, best.North);
        }

        (double east, double north) = Strongest(0, 0, 60_000, 1_000, Noon);
        (east, north) = Strongest(east, north, 1_500, 100, Noon);
        double movedEast = field.WindEast * 120, movedNorth = field.WindNorth * 120;
        (double laterEast, double laterNorth) = Strongest(
            east + movedEast, north + movedNorth, 800, 50, Noon.AddSeconds(120));

        Assert.InRange(laterEast - east, movedEast - 300, movedEast + 300);
        Assert.InRange(laterNorth - north, movedNorth - 300, movedNorth + 300);
    }

    private static WeatherField Built(ulong seed) => new(new WeatherFieldOptions { Seed = seed });

    private static double Range(LocalFrame frame, GeoPosition at)
    {
        LocalPoint point = frame.ToLocal(at);
        return Math.Sqrt((point.EastMetres * point.EastMetres) + (point.NorthMetres * point.NorthMetres));
    }

    // A field given by a function; the frame is that of the default radar.
    private sealed class Field(Func<GeoPosition, LocalFrame, float> value) : IWeatherField
    {
        private readonly LocalFrame _frame = new(new GeoPosition(48, 9, 3_000, VerticalReference.MeanSeaLevel));

        public ulong? Seed => null;

        public float IntensityAt(in GeoPosition position, DateTimeOffset time) => value(position, _frame);
    }
}
