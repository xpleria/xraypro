using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Ppi.Tests;

public sealed class PpiThreadsTests
{
    [Fact]
    public async Task APictureHasTheSameBitsForAnyNumberOfThreads()
    {
        const int Count = 201;
        var heights = new float[Count * Count];
        for (int i = 0; i < heights.Length; i++)
        {
            heights[i] = (float)(40 * Math.Sin(i % Count / 7.0) * Math.Cos(i / Count / 5.0));
        }

        Scene scene = Scene.Create(new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(48, 9, 0, VerticalReference.MeanSeaLevel)),
            Terrain = GroundGrid.Create(
                new TerrainLayout(-4_000, -4_000, 40, Count, Count), heights, new VerticalDatum("test")),
            Credits = CreditSet.None,
        });

        ImmutableArray<Spoke> one = await Ask(1);
        Assert.Equal(180, one.Length);
        Assert.True(one.Select(s => s.Blocks.Span[30]).Distinct().Count() > 20, "the spokes hardly differ");
        foreach (int threads in new[] { 2, -1 })
        {
            ImmutableArray<Spoke> many = await Ask(threads);
            Assert.Equal(one.Length, many.Length);
            for (int i = 0; i < one.Length; i++)
            {
                Assert.Equal(one[i].AzimuthDegrees, many[i].AzimuthDegrees);
                Assert.Equal(one[i].Blocks.ToArray(), many[i].Blocks.ToArray());
                Assert.Equal(one[i].States?.ToArray(), many[i].States?.ToArray());
            }
        }

        async Task<ImmutableArray<Spoke>> Ask(int threads) =>
            (await new PpiRadar(new FixedSceneSource(scene)) { Threads = threads }.ScanAsync(
                new PpiRequest
                {
                    Radar = new PlatformState(
                        new GeoPosition(48, 9, 600, VerticalReference.MeanSeaLevel), null, null, DateTimeOffset.UnixEpoch),
                    Scan = PpiRequest.TallBeam(0, 360, 2, 0, 3_000),
                    BlockLengthMetres = 50,
                },
                TestContext.Current.CancellationToken)).Spokes;
    }
}
