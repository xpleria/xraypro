using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Tests;

/// <summary>Resolution, speckle and noise of whole images.</summary>
public sealed class FinishedImageTests
{
    private static readonly GeoPoint Target = new(50, 9);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static PlatformState Radar(double height = 3000, int seconds = 0)
    {
        GeoPoint below = Geodesy.From(Target, 270, 3000).Point;
        return new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, height, VerticalReference.MeanSeaLevel),
            null, null, DateTimeOffset.UnixEpoch.AddSeconds(seconds));
    }

    private static SarRequest Request(double? orientation = null, PlatformState? radar = null, double width = 60) => new()
    {
        Area = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = Target, SwathWidthMetres = width, OrientationDegrees = orientation }, radar ?? Radar(), 0).Value,
        PixelSpacingMetres = 0.5,
    };

    private static Task<SarImage> Render(SarRequest request, SarOptions? options = null) =>
        new SarImager(new SarImagerTests.Country(), options: options).RenderAsync(request, Token);

    /// <summary>Level ground of one kind.</summary>
    private static FixedSceneSource Level() => new(Scene.Create(new SceneParts
    {
        Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)), Credits = CreditSet.None,
        Terrain = GroundGrid.Create(new TerrainLayout(-500, -500, 500, 3, 3), new float[9], new VerticalDatum("test")),
    }));

    [Theory]
    [InlineData(null)]
    [InlineData(30.0)]
    public async Task TheNumberOfThreadsChangesNoBit(double? orientation)
    {
        SarImage one = await Render(Request(orientation), new SarOptions { MaxDegreeOfParallelism = 1 });
        SarImage many = await Render(Request(orientation), new SarOptions { MaxDegreeOfParallelism = 7 });
        Assert.True(one.Intensity.Span.SequenceEqual(many.Intensity.Span));
        Assert.True(one.Mask.Span.SequenceEqual(many.Mask.Span));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(30.0)]
    public async Task EvenGroundHasTheTracedMeanAndTheKnownSpread(double? orientation)
    {
        SarRequest request = Request(orientation, width: 150);
        SarImage plain = await new SarImager(Level(), options: SarImagerTests.Plain)
            .RenderAsync(request with { ResolutionMetres = 0 }, Token);
        SarImage image = await new SarImager(Level()).RenderAsync(request, Token);
        double noise = Math.Pow(10, -2.5);
        double[] ratios = [.. Enumerable.Range(0, image.Intensity.Length)
            .Select(i => image.Intensity.Span[i] / (plain.Intensity.Span[i] + noise))];
        double mean = ratios.Average();
        Assert.InRange(mean, 0.98, 1.02);
        Assert.InRange(Math.Sqrt(ratios.Average(ratio => (ratio - mean) * (ratio - mean))), 0.48, 0.52);
        Assert.True(plain.Mask.Span.SequenceEqual(image.Mask.Span));
    }

    // In memory a turned image takes the place of the picture it is made from.
    [Theory]
    [InlineData(null, true)]
    [InlineData(0.5, true)]
    [InlineData(0.0, false)]
    [InlineData(3.0, true)]
    public async Task ATurnedImageInMemoryIsTheOneThatASinkGets(double? resolution, bool speckle)
    {
        var options = new SarOptions { Speckle = speckle };
        SarRequest request = Request(30) with { ResolutionMetres = resolution };
        SarImage image = await Render(request, options);
        var sink = new Copy();
        await new SarImager(new SarImagerTests.Country(), options: options).RenderAsync(request, sink, Token);
        Assert.Equal(image.Grid.Rows * image.Grid.Columns, image.Intensity.Length);
        Assert.True(image.Intensity.Span.SequenceEqual(sink.Intensity.ToArray()));
        Assert.True(image.Mask.Span.SequenceEqual(sink.Mask.ToArray()));
    }

    private sealed class Copy : ISarImageSink
    {
        public List<float> Intensity { get; } = [];

        public List<byte> Mask { get; } = [];

        public ValueTask BeginAsync(SarImageHeader header, CancellationToken ct) => default;

        public ValueTask WriteRowsAsync(
            int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct)
        {
            Intensity.AddRange(intensity.Span);
            Mask.AddRange(mask.Span);
            return default;
        }

        public ValueTask CompleteAsync(ProductInfo info, CancellationToken ct) => default;

        public ValueTask AbortAsync(Exception reason) => default;
    }

    [Fact]
    public async Task SeedPlaceAndTimeOfTheRadarChangeTheSpeckle()
    {
        SarImage image = await Render(Request());
        Same(true, image, await Render(Request()));
        Same(false, image, await Render(Request() with { MeasurementSeed = 1 }));
        Same(false, image, await Render(Request(radar: Radar(seconds: 1))));
        SeedUse seed = Assert.Single(image.Info.Seeds, use => use.Purpose == "speckle");
        Assert.Equal(0UL, seed.Value);

        // Without speckle there is no seed, and nothing random is left.
        var smooth = new SarOptions { Speckle = false };
        SarImage one = await Render(Request(), smooth);
        Same(true, one, await Render(Request(radar: Radar(seconds: 1)) with { MeasurementSeed = 1 }, smooth));
        Assert.DoesNotContain(one.Info.Seeds, use => use.Purpose == "speckle");

        static void Same(bool expected, SarImage a, SarImage b) =>
            Assert.Equal(expected, a.Intensity.Span.SequenceEqual(b.Intensity.Span));
    }

    [Fact]
    public async Task AShadowShowsTheNoiseFloor()
    {
        // Far inside a shadow only the noise is left: -20 dB.
        SarImage image = await Render(Request(), new SarOptions { Speckle = false, NoiseFloorDecibels = -20 });
        int columns = image.Grid.Columns;
        int found = 0;
        for (int row = 3; row < image.Grid.Rows - 3; row++)
        {
            for (int column = 3; column < columns - 3; column++)
            {
                if (Enumerable.Range(-3, 7).All(down => image.Mask.Span.Slice(((row + down) * columns) + column - 3, 7)
                    .IndexOfAnyExcept((byte)SarPixelState.Shadow) < 0))
                {
                    found++;
                    Assert.Equal(0.01, image.Intensity.Span[(row * columns) + column], 1e-6);
                }
            }
        }

        Assert.True(found > 20, $"{found} pixels far inside a shadow");
    }

    [Theory]
    [InlineData(0.4, 4, true)]
    [InlineData(8.1, 4, true)]
    [InlineData(double.NaN, 4, true)]
    [InlineData(0.0, 4, true)]
    [InlineData(-1.0, 4, false)]
    [InlineData(null, 0, true)]
    [InlineData(null, 65, true)]
    public async Task ResolutionAndLooksOutOfRangeAreRefused(double? resolution, int looks, bool speckle)
    {
        var country = new SarImagerTests.Country();
        var imager = new SarImager(country, options: new SarOptions { Speckle = speckle });
        var refusal = await Assert.ThrowsAsync<InvalidRequestException>(
            () => imager.RenderAsync(Request() with { ResolutionMetres = resolution, Looks = looks }, Token));
        Assert.Contains(resolution is null ? "Looks" : "ResolutionMetres", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(country.Asked);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(8.0)]
    public async Task TheLimitsOfTheResolutionAreAccepted(double resolution) =>
        Assert.Equal(120, (await Render(Request() with { ResolutionMetres = resolution })).Grid.Rows);

    [Fact]
    public void ANoiseFloorOutOfRangeIsRefused()
    {
        foreach (double bad in new[] { double.NaN, 1, -101 })
        {
            Assert.Throws<InvalidRequestException>(
                () => new SarImager(new SarImagerTests.Country(), options: new SarOptions { NoiseFloorDecibels = bad }));
        }
    }
}
