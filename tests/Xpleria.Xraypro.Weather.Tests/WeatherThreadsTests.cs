using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Weather.Tests;

public sealed class WeatherThreadsTests
{
    // Rain in waves, and none known in the north-west.
    private sealed class Waves : IWeatherField
    {
        public ulong? Seed => null;

        public float IntensityAt(in GeoPosition position, DateTimeOffset time) =>
            position.LatitudeDegrees > 48.03 && position.LongitudeDegrees < 8.97
                ? float.NaN
                : (float)(0.5 + (0.5 * Math.Sin(position.LatitudeDegrees * 700) * Math.Cos(position.LongitudeDegrees * 500)));
    }

    [Fact]
    public async Task APictureHasTheSameBitsForAnyNumberOfThreads()
    {
        ImmutableArray<Spoke> one = await Ask(1);
        Assert.Equal(720, one.Length);
        Assert.Contains(one, s => s.States is not null);
        Assert.True(one.Select(s => s.Blocks.Span[30]).Distinct().Count() > 20, "the spokes hardly differ");
        foreach (int threads in new[] { 2, -1 })
        {
            ImmutableArray<Spoke> many = await Ask(threads);
            Assert.Equal(one.Length, many.Length);
            for (int i = 0; i < one.Length; i++)
            {
                Assert.Equal(
                    (one[i].AzimuthDegrees, one[i].ElevationDegrees), (many[i].AzimuthDegrees, many[i].ElevationDegrees));
                Assert.Equal(one[i].Blocks.ToArray(), many[i].Blocks.ToArray());
                Assert.Equal(one[i].States?.ToArray(), many[i].States?.ToArray());
            }
        }

        static async Task<ImmutableArray<Spoke>> Ask(int threads) =>
            (await new WeatherRadar(new Waves()) { Threads = threads }.ScanAsync(
                new WeatherRequest
                {
                    Radar = new PlatformState(
                        new GeoPosition(48, 9, 3_000, VerticalReference.MeanSeaLevel), null, null, DateTimeOffset.UnixEpoch),
                    Scan = Scan.Create(new Sector(0, 360, 0, 8, 0, 10_000), 2),
                    BlockLengthMetres = 100,
                },
                TestContext.Current.CancellationToken)).Spokes;
    }
}
