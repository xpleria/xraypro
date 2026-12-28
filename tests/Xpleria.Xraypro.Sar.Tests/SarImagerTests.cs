using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;
using Xpleria.Xraypro.Sar.Tests.Imaging;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests;

/// <summary>Whole images from a scene source, with the area it is asked for.</summary>
public sealed class SarImagerTests
{
    private static readonly GeoPoint Target = new(50, 9);
    private static readonly LocalFrame Frame = new(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static PlatformState Radar(double distance, double height, Velocity? velocity = null)
    {
        GeoPoint below = Geodesy.From(Target, 270, distance).Point;
        return new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, height, VerticalReference.MeanSeaLevel),
            velocity, null, DateTimeOffset.UnixEpoch);
    }

    internal static SarRequest Request(
        double width = 60, PlatformState? radar = null, double ground = 0, RangeProjection projection = RangeProjection.Ground) => new()
        {
            Area = RequestConvention.Default.ToSarArea(
                new SarInputs { CentrePoint = Target, SwathWidthMetres = width }, radar ?? Radar(3000, 3000), ground).Value,
            PixelSpacingMetres = 0.5,
            Projection = projection,
        };

    /// <summary>Neither speckle nor noise. With a resolution of 0 the image shows what was traced and nothing else.</summary>
    internal static SarOptions Plain => new() { Speckle = false, NoiseFloorDecibels = null };

    /// <summary>
    /// A hilly country with towers, of which every request gets only the part it asks for. Its bounds are made wider by
    /// the given heights.
    /// </summary>
    internal sealed class Country(double tooLow = 0, double tooHigh = 0) : ISceneSource
    {
        private const double Spacing = 2;

        public List<GeoBounds> Asked { get; } = [];

        public GeoBounds? Given { get; private set; }

        /// <summary>Gives this much more on every side than it is asked for.</summary>
        public double MoreMetres { get; init; }

        /// <summary>Top of a mast 3 km to the north, too far away to appear in an image; null means no mast.</summary>
        public float? MastTopMetres { get; init; }

        public Func<int, HeightExtent, HeightExtent> Change { get; init; } = (_, extent) => extent;

        private static double Ground(double east, double north) =>
            (15 * Math.Sin(east / 37) * Math.Cos(north / 29)) - (25 * Math.Exp(-((east + 60) * (east + 60)) / 400));

        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct)
        {
            // One imager may serve several requests at once.
            int round;
            lock (Asked)
            {
                Asked.Add(request.LoadedArea);
                round = Asked.Count;
            }

            return new ValueTask<HeightExtent>(Change(round, new HeightExtent(-40 - tooLow, 16 + tooHigh, 60 + tooHigh)));
        }

        public ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
        {
            Given = request.LoadedArea;
            GeoBounds area = request.LoadedArea;
            LocalPoint[] corners = [.. new[]
            {
                new GeoPoint(area.SouthDegrees, area.WestDegrees), new(area.SouthDegrees, area.EastDegrees),
                new(area.NorthDegrees, area.WestDegrees), new(area.NorthDegrees, area.EastDegrees),
            }.Select(point => request.Frame.ToLocal(
                new GeoPosition(point.LatitudeDegrees, point.LongitudeDegrees, 0, VerticalReference.MeanSeaLevel)))];
            (double west, double east) = (Down(corners.Min(c => c.EastMetres) - MoreMetres), Up(corners.Max(c => c.EastMetres) + MoreMetres));
            (double south, double north) = (Down(corners.Min(c => c.NorthMetres) - MoreMetres), Up(corners.Max(c => c.NorthMetres) + MoreMetres));
            var layout = new TerrainLayout(west, south, Spacing, (int)((east - west) / Spacing) + 1, (int)((north - south) / Spacing) + 1);
            var builder = new TerrainGridBuilder(layout, new VerticalDatum("test"));
            for (int row = 0; row < layout.Rows; row++)
            {
                for (int column = 0; column < layout.Columns; column++)
                {
                    builder.Set(column, row, (float)Ground(west + (column * Spacing), south + (row * Spacing)));
                }
            }

            var parts = new SceneParts { Frame = request.Frame, Terrain = builder.ToGround(), Credits = CreditSet.None };

            // Towers in front of the image, in it and behind it. Only those that touch the area are in the scene.
            for (int i = -30; i <= 30; i++)
            {
                (float x, float y) = ((i * 11) + 3, (i * 7 % 25) + 1);
                if (x + 6 > west && x < east && y + 6 > south && y < north)
                {
                    parts.Solids.Add(LineTracerTests.Box(x, x + 6, y, y + 6, 20 + (Math.Abs(i) % 5 * 10)) with { BaseUpMetres = -45 });
                }
            }

            if (MastTopMetres is float top)
            {
                parts.Solids.Add(LineTracerTests.Box(0, 6, 3000, 3006, top));
            }

            return new ValueTask<Scene>(Scene.Create(parts));
        }

        private static double Down(double metres) => Math.Floor(metres / Spacing) * Spacing;

        private static double Up(double metres) => Math.Ceiling(metres / Spacing) * Spacing;
    }

    [Theory]
    [InlineData(RangeProjection.Ground)]
    [InlineData(RangeProjection.Slant)]
    public async Task BoundsThatAreFarTooWideChangeNoBit(RangeProjection projection)
    {
        SarRequest request = Request(projection: projection);
        var tight = new Country();
        var wide = new Country(300, 500);
        SarImage image = await new SarImager(tight).RenderAsync(request, Token);
        SarImage other = await new SarImager(wide).RenderAsync(request, Token);
        Assert.True(Width(wide.Given!.Value) > 4 * Width(tight.Given!.Value));
        Assert.True(image.Mask.Span.SequenceEqual(other.Mask.Span));
        Assert.True(image.Intensity.Span.SequenceEqual(other.Intensity.Span));

        // Nor does more of the country than was asked for: the margins hold everything that matters.
        SarImage more = await new SarImager(new Country { MoreMetres = 500 }).RenderAsync(request, Token);
        Assert.True(image.Mask.Span.SequenceEqual(more.Mask.Span));
        Assert.True(image.Intensity.Span.SequenceEqual(more.Intensity.Span));

        // Lit places and shadows both appear, or the test shows little.
        int lit = image.Mask.Span.Count((byte)SarPixelState.Lit);
        Assert.InRange(lit, image.Mask.Length / 10, image.Mask.Length * 9 / 10);

        static double Width(GeoBounds area) => area.EastDegrees - area.WestDegrees;
    }

    [Fact]
    public async Task TheAreaShrinksUntilItHardlyChanges()
    {
        // The first question reaches from the point below the radar to where a top at its height appears at the far edge:
        // that lies sqrt(3030^2 + 3000^2) - 3030 = 1,234 m behind it.
        var steady = new Country();
        await new SarImager(steady, options: Plain).RenderAsync(Request() with { ResolutionMetres = 0 }, Token);
        Assert.Equal(2, steady.Asked.Count);
        Assert.Equal(steady.Asked[1], steady.Given);
        Assert.True(steady.Asked[0].Contains(Geodesy.From(Target, 270, 2999).Point));
        Assert.True(steady.Asked[0].Contains(Geodesy.From(Target, 90, 1262).Point));
        Assert.False(steady.Asked[0].Contains(Geodesy.From(Target, 90, 1270).Point));

        // A high mast that leaves the area with the second question.
        var shrinking = new Country { Change = (round, extent) => round == 1 ? extent with { HighestTopMetres = 2000 } : extent };
        await new SarImager(shrinking, options: Plain).RenderAsync(Request() with { ResolutionMetres = 0 }, Token);
        Assert.Equal(3, shrinking.Asked.Count);
        Assert.Equal(steady.Given, shrinking.Given);

        // Bounds that fall slowly. Every area on the way is right, so the last one is taken.
        var slow = new Country { Change = (round, extent) => extent with { HighestTopMetres = 2900 * Math.Pow(0.7, round) } };
        SarImage image = await new SarImager(slow, options: Plain).RenderAsync(Request() with { ResolutionMetres = 0 }, Token);
        Assert.Equal(SceneLoader.MostRounds, slow.Asked.Count);
        for (int i = 1; i < slow.Asked.Count; i++)
        {
            Assert.True(Holds(slow.Asked[i - 1], slow.Asked[i]));
        }

        Assert.True(Holds(slow.Asked[^1], slow.Given!.Value));
        Assert.True(Holds(slow.Given.Value, steady.Given!.Value));
        Assert.NotNull(image);

        // Two areas can share an edge, whose place is calculated anew: a micrometre is allowed.
        static bool Holds(GeoBounds outer, GeoBounds inner) =>
            outer.Contains(new GeoPoint(inner.SouthDegrees + 1e-11, inner.WestDegrees + 1e-11))
            && outer.Contains(new GeoPoint(inner.NorthDegrees - 1e-11, inner.EastDegrees - 1e-11));
    }

    [Fact]
    public async Task ABuildingInFrontOfTheImageThrowsItsShadowIntoIt()
    {
        // Level ground at the reference height, and 20 m in front of the near edge the end of a building of 20 m. The
        // radar is 3,000 m high and 9,980 m from that end: the shadow is 66.98 m long, so 47 m of it lie in the image.
        SarImage image = await new SarImager(new LevelTown(-60, -50, 20)).RenderAsync(Request(60, Radar(10030, 3000)), Token);
        ReadOnlySpan<byte> middle = image.Mask.Span.Slice(60 * image.Grid.Columns, image.Grid.Columns);
        Assert.Equal(0, middle.IndexOf((byte)SarPixelState.Shadow));
        Assert.InRange((middle.LastIndexOf((byte)SarPixelState.Shadow) + 1) * 0.5, 46.4, 47.8);
        Assert.InRange(middle.IndexOf((byte)SarPixelState.Lit) * 0.5, 46.4, 47.8);
    }

    [Fact]
    public async Task ASceneOnAnotherTerrainThanTheSeriesIsRefused()
    {
        // The source places the area on one terrain and then builds the scene on another.
        var imager = new SarImager(new LevelTown(-60, -50, 20));
        SarArea area = (await imager.ResolveAsync(
            new SarInputs { CentrePoint = Target, SwathWidthMetres = 60 }, Radar(3000, 3000), Token)).Value;
        Assert.Equal("other", area.Series.Scene.Terrain!.SourceId);
        var refusal = await Assert.ThrowsAsync<DataUnavailableException>(
            () => imager.RenderAsync(new SarRequest { Area = area, PixelSpacingMetres = 0.5 }, Token));
        Assert.Equal("other", refusal.SourceId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(30.0)]
    public async Task AnImageThatFitsInNoArrayIsRefusedBeforeAnythingIsLoaded(double? orientation)
    {
        // 50,000 x 50,000 pixels. Turned, the picture is made as a whole, also for a sink.
        SarArea area = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = Target, SwathWidthMetres = 1000, OrientationDegrees = orientation }, Radar(10000, 3000), 0).Value;
        var country = new Country();
        var imager = new SarImager(country, options: Unlimited);
        var request = new SarRequest { Area = area, PixelSpacingMetres = 0.02 };
        var refusal = await Assert.ThrowsAsync<RequestTooLargeException>(() => imager.RenderAsync(request, Token));
        Assert.InRange(refusal.FittingPixelSpacingMetres!.Value, 0.0215, 0.022);
        if (orientation is not null)
        {
            await Assert.ThrowsAsync<RequestTooLargeException>(() => imager.RenderAsync(request, new Listener(), Token));
        }

        Assert.Empty(country.Asked);
    }

    [Fact]
    public async Task ThePixelSizeOfARefusalGivesAnImage()
    {
        SarArea area = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = Target, SwathWidthMetres = 1000 }, Radar(3000, 3000), 0).Value;
        var refused = new SarRequest { Area = area, PixelSpacingMetres = 0.02 };
        var refusal = await Assert.ThrowsAsync<RequestTooLargeException>(
            () => new SarImager(new Country(), options: Unlimited).RenderAsync(refused, Token));
        double spacing = refusal.FittingPixelSpacingMetres!.Value;

        // The whole picture is accepted. It would have two thousand million pixels, so a small part of it is made, on
        // terrain that is ten times as wide as the whole.
        ImagePlacement whole = ImagePlacement.Create(area, spacing, RangeProjection.Ground);
        new SizeLimits(whole, true, null, true, 4, 32768, 100, long.MaxValue, long.MaxValue).Check(0);
        var parts = new SceneParts
        {
            Frame = Frame, Credits = CreditSet.None,
            Terrain = GroundGrid.Create(new TerrainLayout(-5000, -5000, 10000, 2, 2), [0, 0, 0, 0], new VerticalDatum("test")),
        };
        parts.Surfaces.Add(new SurfacePatch
        {
            Class = SurfaceClass.Water, OutlineOrigin = ValueOrigin.Tagged,
            Outline = [new(-5000, -5000), new(0, -5000), new(0, 5000), new(-5000, 5000)],
        });
        SarImage image = await new SarImager(new FixedSceneSource(Scene.Create(parts)), options: Plain)
            .RenderAsync(Request(4) with { PixelSpacingMetres = spacing }, Token);
        Assert.InRange(image.Grid.Columns, 180, 190);
        int middle = image.Grid.Rows / 2 * image.Grid.Columns;
        float water = image.Intensity.Span[middle + 10];
        float ground = image.Intensity.Span[middle + image.Grid.Columns - 10];
        Assert.True(water > 0 && ground > 1.5 * water, $"{water} on water, {ground} on the ground");
    }

    [Theory]
    [InlineData(9)]
    [InlineData(180)]
    [InlineData(-179.99)]
    public async Task TheAreaShrinksAlsoAcrossTheDateLine(double longitude)
    {
        var target = new GeoPoint(50, longitude);
        GeoPoint below = Geodesy.From(target, 270, 3000).Point;
        var radar = new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
            null, null, DateTimeOffset.UnixEpoch);
        SarArea area = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = target, SwathWidthMetres = 60 }, radar, 0).Value;
        var country = new Country();
        await new SarImager(country).RenderAsync(new SarRequest { Area = area, PixelSpacingMetres = 0.5 }, Token);
        Assert.Equal(2, country.Asked.Count);
    }

    private static SarOptions Unlimited => new() { MaxPixels = long.MaxValue, MaxMemoryBytes = long.MaxValue };

    [Theory]
    [InlineData(null)]
    [InlineData(30.0)]
    public async Task AnImageAboveMaxPixelsIsRefusedWithAPixelSizeThatFits(double? orientation)
    {
        SarArea area = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = Target, SwathWidthMetres = 60, OrientationDegrees = orientation }, Radar(3000, 3000), 0).Value;
        var request = new SarRequest { Area = area, PixelSpacingMetres = 0.5 };
        ImageGrid grid = ImagePlacement.Create(area, 0.5, RangeProjection.Ground).Grid;
        long pixels = (long)grid.Rows * grid.Columns;
        await new SarImager(new Country(), options: new SarOptions { MaxPixels = pixels }).RenderAsync(request, Token);

        var country = new Country();
        var imager = new SarImager(country, options: new SarOptions { MaxPixels = pixels - 1 });
        var refusal = await Assert.ThrowsAsync<RequestTooLargeException>(() => imager.RenderAsync(request, new Listener(), Token));
        Assert.Contains($"{pixels} pixels; MaxPixels allows {pixels - 1};", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(country.Asked);
        double fitting = refusal.FittingPixelSpacingMetres!.Value;
        Assert.InRange(fitting, 0.5, 0.53);
        SarImage image = await imager.RenderAsync(request with { PixelSpacingMetres = fitting }, Token);
        Assert.InRange((long)image.Grid.Rows * image.Grid.Columns, 1, pixels - 1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(30.0)]
    public async Task AnImageAboveMaxMemoryBytesIsRefusedWithAPixelSizeThatFits(double? orientation)
    {
        // 3,000 x 3,000 pixels take 45 MB, turned twice as much.
        const long Most = 30_000_000;
        SarArea area = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = Target, SwathWidthMetres = 60, OrientationDegrees = orientation }, Radar(3000, 3000), 0).Value;
        var request = new SarRequest { Area = area, PixelSpacingMetres = 0.02 };
        var country = new Country();
        var imager = new SarImager(country, options: new SarOptions { MaxMemoryBytes = Most });
        var refusal = await Assert.ThrowsAsync<RequestTooLargeException>(() => imager.RenderAsync(request, Token));
        Assert.Contains($"MaxMemoryBytes allows {Most};", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(country.Asked);

        // Once the scene is known, it may need a coarser pixel. That one leaves room for the tree, so it fits.
        double fitting = refusal.FittingPixelSpacingMetres!.Value;
        SarImage? image = null;
        for (int refusals = 0; image is null; refusals++)
        {
            try
            {
                image = await imager.RenderAsync(request with { PixelSpacingMetres = fitting }, Token);
            }
            catch (RequestTooLargeException again) when (refusals < 1)
            {
                Assert.NotEmpty(country.Asked);
                Assert.InRange(again.FittingPixelSpacingMetres!.Value, fitting, 0.5);
                fitting = again.FittingPixelSpacingMetres.Value;
            }
        }

        // The rays of one block alone need 18 MB.
        var small = new SarImager(country, options: new SarOptions { MaxMemoryBytes = 1_000_000 });
        Assert.Null((await Assert.ThrowsAsync<RequestTooLargeException>(
            () => small.RenderAsync(request, Token))).FittingPixelSpacingMetres);
    }

    [Theory]
    [InlineData(30, "mesh")]
    [InlineData(40, "tree")]
    [InlineData(50, null)]
    public async Task TheSceneCountsWithItsRealSize(int megabytes, string? refusedAfter)
    {
        // Heights of 16 MB, their pyramid of 11 MB and 18 MB for the rays of one block. The image itself is small.
        const int Side = 2001;
        Scene scene = Scene.Create(new SceneParts
        {
            Frame = Frame, Credits = CreditSet.None,
            Terrain = GroundGrid.Create(
                new TerrainLayout(-1000, -1000, 1, Side, Side), new float[Side * Side], new VerticalDatum("test")),
        });
        var tracer = new CountsScenes();
        var sink = new Listener();
        var imager = new SarImager(
            new FixedSceneSource(scene), options: new SarOptions { MaxMemoryBytes = megabytes * 1_000_000L }, tracer: tracer);
        Task<ProductInfo> image = imager.RenderAsync(Request(), sink, Token);
        if (refusedAfter is null)
        {
            await image;
            Assert.Contains("complete", sink.Calls);
        }
        else
        {
            await Assert.ThrowsAsync<RequestTooLargeException>(() => image);
            Assert.Empty(sink.Calls);
        }

        Assert.Equal(refusedAfter == "mesh" ? 0 : 1, tracer.Prepared);
        Assert.Equal(tracer.Prepared, tracer.Released);
    }

    /// <summary>Traces like the processor and counts the scenes it prepares and releases.</summary>
    internal sealed class CountsScenes : IRayTracer
    {
        public int Prepared { get; private set; }

        public int Released { get; private set; }

        public string Name => "test";

        public async ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct)
        {
            Prepared++;
            return new Counted(this, await new ProcessorRayTracer().PrepareAsync(geometry, ct));
        }

        private sealed class Counted(CountsScenes owner, IRayScene inner) : IRayScene
        {
            public int PreferredBatchSize => inner.PreferredBatchSize;

            public long SizeBytes => inner.SizeBytes;

            public ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct) =>
                inner.TraceAsync(rays, hits, query, ct);

            public ValueTask DisposeAsync()
            {
                owner.Released++;
                return inner.DisposeAsync();
            }
        }
    }

    [Fact]
    public void ManyCoresGetFewerBlocksInsteadOfARefusal()
    {
        ImagePlacement placement = ImagePlacement.Create(Request().Area, 0.5, RangeProjection.Ground);
        var limits = new SizeLimits(placement, true, null, true, 4, 32768, 100, 110_000_000, 2_000_000_000);
        limits.Check(0);
        Assert.Equal(8, limits.Share(0, 8).Threads);
        (int threads, long left) = limits.Share(0, 1000);
        Assert.InRange(threads, 50, 200);
        Assert.InRange(left, 0, 20_000_000);
        Assert.InRange(limits.Share(1_000_000_000, 1000).Threads, threads / 3, (threads / 2) + 1);
        Assert.Equal(1, limits.Share(1_970_000_000, 1000).Threads);
    }

    [Fact]
    public void LimitsBelowOneAreRefused()
    {
        Assert.Throws<InvalidRequestException>(() => new SarImager(new Country(), options: new SarOptions { MaxPixels = 0 }));
        Assert.Throws<InvalidRequestException>(() => new SarImager(new Country(), options: new SarOptions { MaxMemoryBytes = 0 }));
        Assert.Throws<InvalidRequestException>(() => new SarImager(new Country(), options: new SarOptions { MaxConcurrentImages = 0 }));
        Assert.Throws<InvalidRequestException>(() => new SarImager(new Country(), options: new SarOptions { MaxRays = 0 }));
    }

    [Fact]
    public async Task AnEstimateLoadsNothingAndNamesAPixelSizeThatFits()
    {
        var country = new Country();
        SarRequest request = Request();
        SarEstimate usual = new SarImager(country).Estimate(request);
        ImageGrid grid = ImagePlacement.Create(request.Area, 0.5, RangeProjection.Ground).Grid;
        Assert.Equal((long)grid.Rows * grid.Columns, usual.Pixels);
        Assert.Equal(0.5, usual.FittingPixelSpacingMetres);
        Assert.Equal(usual.Pixels * 5, usual.InMemoryBytes - usual.MemoryBytes);

        var tight = new SarImager(country, options: new SarOptions { MaxRays = usual.Rays / 2 });
        SarEstimate above = tight.Estimate(request);
        Assert.Equal(usual.Rays, above.Rays);
        double fitting = above.FittingPixelSpacingMetres!.Value;
        Assert.InRange(fitting, 0.7, 0.8);
        Assert.Equal(fitting, tight.Estimate(request with { PixelSpacingMetres = fitting }).FittingPixelSpacingMetres);
        var refusal = await Assert.ThrowsAsync<RequestTooLargeException>(() => tight.RenderAsync(request, Token));
        Assert.Contains("MaxRays allows", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(fitting, refusal.FittingPixelSpacingMetres);
        Assert.Empty(country.Asked);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    public async Task RaysAreCountedWhileTheImageIsMade(int threads)
    {
        // Counts every ray that reaches the tracer.
        var counter = new CountsRays();
        await new SarImager(new Country(), options: new SarOptions { MaxDegreeOfParallelism = threads }, tracer: counter)
            .RenderAsync(Request(), Token);
        long used = counter.Rays;

        // The estimate can lie above or below, so the budget itself is asked.
        var exact = new RayBudget(used, 10);
        exact.Take((int)used);
        exact.Finish(4);
        Assert.Contains("40 %", Assert.Throws<RequestTooLargeException>(() => exact.Take(1)).Message, StringComparison.Ordinal);

        long expected = new SarImager(new Country()).Estimate(Request()).Rays;
        Assert.InRange(used, expected / 4, expected * 4);
    }

    // A long image has handed over most of its blocks by then. In a short one with reflections the first rows still wait
    // for what the rows after them add, so it stops before the sink knows of it.
    [Theory]
    [InlineData(400, 0, true)]
    [InlineData(60, 100, false)]
    public async Task AnImageThatRunsOutOfRaysTellsItsSinkOnce(double length, double reflection, bool begun)
    {
        // Neighbouring rays on level ground seem to hit different surfaces far apart, so most pairs are halved. The
        // estimate cannot know of that.
        FixedSceneSource scenes = Fixed((_, _) => 0, []);
        var inputs = new SarInputs { CentrePoint = Target, SwathWidthMetres = 60, AlongTrackLengthMetres = length };
        var request = new SarRequest
        {
            Area = RequestConvention.Default.ToSarArea(inputs, Radar(10_000, 3000), 0).Value, PixelSpacingMetres = 0.5,
        };
        var options = new SarOptions
        {
            MaxRays = long.MaxValue, MaxDegreeOfParallelism = 1, MaxReflectionMetres = reflection,
        };
        var counter = new CountsRays(noisy: true);
        await new SarImager(scenes, options: options, tracer: counter).RenderAsync(request, Token);

        var sink = new Listener();
        var imager = new SarImager(
            scenes, options: options with { MaxRays = counter.Rays * 2 / 3 }, tracer: new CountsRays(noisy: true));
        var refusal = await Assert.ThrowsAsync<RequestTooLargeException>(() => imager.RenderAsync(request, sink, Token));
        Assert.Contains("was finished", refusal.Message, StringComparison.Ordinal);
        if (!begun)
        {
            Assert.Empty(sink.Calls);
            return;
        }

        Assert.Equal("begin", sink.Calls[0]);
        Assert.Contains("rows", sink.Calls);
        Assert.DoesNotContain("complete", sink.Calls);
        Assert.Single(sink.Calls, call => call.StartsWith("abort", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AHighDeckDoesNotUseUpTheUsualRays()
    {
        // The deck lies across all lines, 4,000 m up. Each ray that misses it is traced in nine layers of 500 m.
        Solid box = LineTracerTests.Box(0, 10, -500, 500, 4000);
        FixedSceneSource scenes = Fixed((_, _) => 0, [box with { UndersideUpMetres = box.TopUpMetres with { Value = 3995 } }]);
        SarRequest request = Request(radar: Radar(10_000, 6000)) with { PixelSpacingMetres = 4 };
        var counter = new CountsRays();
        Assert.NotNull(await new SarImager(scenes, tracer: counter).RenderAsync(request, Token));

        // A limit of the user's own stays exact.
        await new SarImager(scenes, options: new SarOptions { MaxRays = counter.Rays }).RenderAsync(request, Token);
        var tight = new SarImager(scenes, options: new SarOptions { MaxRays = counter.Rays - 1 });
        var refusal = await Assert.ThrowsAsync<RequestTooLargeException>(() => tight.RenderAsync(request, Token));
        Assert.Contains("was finished", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASteepSlopeIsRefusedBeforeTheFirstRay()
    {
        // The beam falls by 0.3 m per metre and the ground by 0.25.
        FixedSceneSource scenes = Fixed((east, _) => -0.25 * Math.Clamp(east, -100, 100), []);
        SarRequest request = Request(radar: Radar(10_000, 3000));
        long level = new SarImager(scenes).Estimate(request).Rays;
        var counter = new CountsRays();
        var sink = new Listener();
        var imager = new SarImager(scenes, options: new SarOptions { MaxRays = level * 2 }, tracer: counter);
        var refusal = await Assert.ThrowsAsync<RequestTooLargeException>(() => imager.RenderAsync(request, sink, Token));
        Assert.Contains("MaxRays allows", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(0, counter.Rays);
        Assert.Empty(sink.Calls);

        // The size it names passes.
        Assert.NotNull(await imager.RenderAsync(
            request with { PixelSpacingMetres = refusal.FittingPixelSpacingMetres!.Value }, Token));
    }

    internal static FixedSceneSource Fixed(Func<double, double, double> height, IEnumerable<Solid> solids)
    {
        const int Side = 1001;
        var heights = new float[Side * Side];
        for (int i = 0; i < heights.Length; i++)
        {
            heights[i] = (float)height((i % Side * 2) - 1000, (i / Side * 2) - 1000);
        }

        var parts = new SceneParts
        {
            Frame = Frame, Credits = CreditSet.None,
            Terrain = GroundGrid.Create(new TerrainLayout(-1000, -1000, 2, Side, Side), heights, new VerticalDatum("test")),
        };
        foreach (Solid solid in solids)
        {
            parts.Solids.Add(solid);
        }

        return new FixedSceneSource(Scene.Create(parts));
    }

    /// <summary>Traces like the processor and counts the rays. If wanted, it moves the hits on terrain by up to 4 m.</summary>
    private sealed class CountsRays(bool noisy = false) : IRayTracer
    {
        private long _rays;

        public long Rays => Volatile.Read(ref _rays);

        public string Name => "counts";

        public async ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct) =>
            new Counted(this, noisy, await new ProcessorRayTracer().PrepareAsync(geometry, ct));

        private sealed class Counted(CountsRays owner, bool noisy, IRayScene inner) : IRayScene
        {
            public int PreferredBatchSize => inner.PreferredBatchSize;

            public long SizeBytes => inner.SizeBytes;

            public async ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct)
            {
                Interlocked.Add(ref owner._rays, rays.Length);
                await inner.TraceAsync(rays, hits, query, ct);
                for (int i = 0; noisy && query == RayQuery.Nearest && i < rays.Length; i++)
                {
                    RayHit hit = hits.Span[i];
                    uint noise = BitConverter.SingleToUInt32Bits(rays.Span[i].Direction.Z) * 2654435761 >> 30;
                    if (!hit.IsMiss)
                    {
                        // The two triangles of a terrain cell have numbers that differ in the last bit.
                        hits.Span[i] = hit with { Distance = hit.Distance + noise, PrimitiveId = hit.PrimitiveId ^ (noise & 1) };
                    }
                }
            }

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }

    /// <summary>Gives its scenes only when it is told to, and counts who asked.</summary>
    private sealed class Held : ISceneSource
    {
        private readonly Country _country = new();
        private readonly SemaphoreSlim _asked = new(0);
        private readonly SemaphoreSlim _given = new(0);
        private int _count;

        public int Count => Volatile.Read(ref _count);

        /// <summary>Waits until one more image has asked for its scene.</summary>
        public Task Asked() => _asked.WaitAsync(Token);

        public void Give(int scenes) => _given.Release(scenes);

        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct) =>
            _country.GetTerrainAsync(request, ct);

        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct) =>
            _country.GetHeightExtentAsync(request, ct);

        public async ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref _count);
            _asked.Release();
            await _given.WaitAsync(ct);
            return await _country.GetSceneAsync(request, ct);
        }
    }

    [Fact]
    public async Task AnImageWaitsForAPlaceAndCanBeCancelledThere()
    {
        var source = new Held();
        var imager = new SarImager(source);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        Task<SarImage> first = imager.RenderAsync(Request(), Token);
        await source.Asked();
        Task<SarImage> given = imager.RenderAsync(Request(), stop.Token);
        Task<SarImage> third = imager.RenderAsync(Request(), Token);

        // One that is too large is refused at once, although no place is free.
        await Assert.ThrowsAsync<RequestTooLargeException>(
            () => imager.RenderAsync(Request(width: 2000) with { PixelSpacingMetres = 0.1 }, Token));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => given);
        Assert.Equal((1, false, false), (source.Count, first.IsCompleted, third.IsCompleted));

        source.Give(2);
        SarImage one = await first;
        SarImage other = await third;
        Assert.Equal(2, source.Count);
        Assert.True(one.Intensity.Span.SequenceEqual(other.Intensity.Span));
    }

    [Fact]
    public async Task AsManyImagesAsAllowedAreMadeAtOnce()
    {
        var source = new Held();
        var imager = new SarImager(source, options: new SarOptions { MaxConcurrentImages = 2 });
        Task<SarImage>[] images = [.. Enumerable.Range(0, 3).Select(_ => imager.RenderAsync(Request(), Token))];
        await source.Asked();
        await source.Asked();
        Assert.Equal(2, source.Count);
        source.Give(3);
        await Task.WhenAll(images);
        Assert.Equal(3, source.Count);
    }

    [Fact]
    public async Task AnImageThatFailsOrIsCancelledGivesItsPlaceBack()
    {
        var source = new Held();
        var imager = new SarImager(source);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        Task<SarImage> cancelled = imager.RenderAsync(Request(), stop.Token);
        await source.Asked();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);

        source.Give(2);
        await Assert.ThrowsAsync<IOException>(() => imager.RenderAsync(Request(), new Listener(failsWithRows: true), Token));
        Assert.NotNull(await imager.RenderAsync(Request(), Token));
    }

    /// <summary>Notes the calls, and may fail or do something in the first one.</summary>
    private sealed class Listener(Action<SarImageHeader>? begin = null, bool failsWithRows = false) : ISarImageSink
    {
        public List<string> Calls { get; } = [];

        public ValueTask BeginAsync(SarImageHeader header, CancellationToken ct)
        {
            Calls.Add("begin");
            begin?.Invoke(header);
            return default;
        }

        public ValueTask WriteRowsAsync(
            int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct)
        {
            Calls.Add("rows");
            return failsWithRows ? throw new IOException("full") : default;
        }

        public ValueTask CompleteAsync(ProductInfo info, CancellationToken ct)
        {
            Calls.Add("complete");
            return default;
        }

        public ValueTask AbortAsync(Exception reason)
        {
            Calls.Add("abort " + reason.Message);
            return default;
        }
    }

    /// <summary>Traces like the processor, but its scenes fail when they are released.</summary>
    private sealed class FailsAtTheEnd : IRayTracer
    {
        public int Released { get; private set; }

        public string Name => "test";

        public async ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct) =>
            new Prepared(this, await new ProcessorRayTracer().PrepareAsync(geometry, ct));

        private sealed class Prepared(FailsAtTheEnd owner, IRayScene inner) : IRayScene
        {
            public int PreferredBatchSize => inner.PreferredBatchSize;

            public long SizeBytes => inner.SizeBytes;

            public ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct) =>
                inner.TraceAsync(rays, hits, query, ct);

            public async ValueTask DisposeAsync()
            {
                await inner.DisposeAsync();
                owner.Released++;
                throw new RayTracerException("release");
            }
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(30.0)]
    public async Task ARaySceneIsReleasedBeforeTheImageIsComplete(double? orientation)
    {
        SarArea area = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = Target, SwathWidthMetres = 60, OrientationDegrees = orientation }, Radar(3000, 3000), 0).Value;
        var request = new SarRequest { Area = area, PixelSpacingMetres = 0.5 };
        var tracer = new FailsAtTheEnd();
        var sink = new Listener();
        var failure = await Assert.ThrowsAsync<RayTracerException>(
            () => new SarImager(new Country(), options: new SarOptions { FallBackToProcessor = false }, tracer: tracer)
                .RenderAsync(request, sink, Token));
        Assert.Equal("release", failure.Message);
        Assert.DoesNotContain("complete", sink.Calls);
        Assert.Equal(1, tracer.Released);

        // A failure before that counts more, and the sink hears the same as the caller.
        var full = new Listener(failsWithRows: true);
        tracer = new FailsAtTheEnd();
        if (orientation is null)
        {
            await Assert.ThrowsAsync<IOException>(
                () => new SarImager(new Country(), tracer: tracer).RenderAsync(request, full, Token));
            Assert.Equal(["begin", "rows", "abort full"], full.Calls);
            Assert.Equal(1, tracer.Released);
        }
    }

    [Fact]
    public async Task ASinkCannotChangeTheNoticesOfTheResult()
    {
        var sink = new Listener(header => Assert.Throws<NotSupportedException>(() => ((IList<Notice>)header.Notices).Clear()));
        ProductInfo info = await new SarImager(new Country())
            .RenderAsync(Request(radar: Radar(3000, 3000, new Velocity(200, 0, 0))), sink, Token);
        Assert.Single(info.Notices);
        Assert.Equal("complete", sink.Calls[^1]);
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(299, true)]
    [InlineData(400, true)]
    public async Task ATopThatNoRayReachesIsReported(float top, bool reported)
    {
        var parts = new SceneParts
        {
            Frame = Frame, Credits = CreditSet.None,
            Terrain = GroundGrid.Create(new TerrainLayout(-300, -300, 600, 2, 2), [0, 0, 0, 0], new VerticalDatum("test")),
        };
        parts.Solids.Add(LineTracerTests.Box(100, 106, -10, 10, top));
        SarImage image = await new SarImager(new FixedSceneSource(Scene.Create(parts)))
            .RenderAsync(Request(10, Radar(300, 300)), Token);
        Assert.Equal(reported ? ["sar.high-top"] : [], image.Info.Notices.Select(notice => notice.Code));

        // Heights in the scene are not above sea level, so none is given.
        Assert.All(image.Info.Notices, notice => Assert.DoesNotContain(notice.Text, char.IsDigit));
    }

    /// <summary>Level ground at height 0 with one building. Its bounds are exact for the area asked for.</summary>
    private sealed class LevelTown(float west, float east, float top) : ISceneSource
    {
        private static readonly GroundGrid Level =
            GroundGrid.Create(new TerrainLayout(-500, -500, 1000, 2, 2), [0, 0, 0, 0], new VerticalDatum("test"));

        public ValueTask<TerrainResult> GetTerrainAsync(SceneRequest request, CancellationToken ct) =>
            new(new TerrainResult(request.Frame, Level, new TerrainOrigin("other", "1", null), CreditSet.None, []));

        public ValueTask<HeightExtent> GetHeightExtentAsync(SceneRequest request, CancellationToken ct) =>
            new(new HeightExtent(0, 0, Touches(request) ? top : 0));

        public ValueTask<Scene> GetSceneAsync(SceneRequest request, CancellationToken ct)
        {
            var parts = new SceneParts
            {
                Frame = request.Frame, Credits = CreditSet.None, Terrain = Level,
            };
            if (Touches(request))
            {
                parts.Solids.Add(LineTracerTests.Box(west, east, -15, 15, top));
            }

            return new ValueTask<Scene>(Scene.Create(parts));
        }

        private bool Touches(SceneRequest request) =>
            East(request, request.LoadedArea.WestDegrees) < east && East(request, request.LoadedArea.EastDegrees) > west;

        private static double East(SceneRequest request, double longitude) =>
            request.Frame.ToLocal(new GeoPosition(Target.LatitudeDegrees, longitude, 0, VerticalReference.MeanSeaLevel)).EastMetres;
    }

    [Fact]
    public async Task BoundsThatAreNotInOrderAreRefused()
    {
        foreach (HeightExtent bad in new HeightExtent[] { new(double.NaN, 0, 0), new(5, 0, 10), new(0, 10, 5), new(0, 1, double.PositiveInfinity) })
        {
            await Assert.ThrowsAsync<InvalidRequestException>(
                () => new SarImager(new Country { Change = (_, _) => bad }).RenderAsync(Request(), Token));
        }
    }

    [Fact]
    public async Task ASceneInAnotherFrameIsRefused()
    {
        var country = new Country();
        Scene here = await country.GetSceneAsync(
            new SceneRequest
            {
                Frame = Frame, LoadedArea = new GeoBounds(49.999, 8.999, 50.001, 9.001), SmallestDetailMetres = 1,
                RequestedArea = SceneFootprint.FromQuad(Request().Area.Corners), Time = DateTimeOffset.UnixEpoch,
            },
            Token);
        var fixedScene = new SarImager(new FixedSceneSource(here));
        Assert.NotNull(await fixedScene.RenderAsync(Request(), Token));

        GeoPoint beside = Geodesy.From(Target, 0, 20).Point;
        SarArea area = RequestConvention.Default.ToSarArea(
            new SarInputs { CentrePoint = beside, SwathWidthMetres = 60 }, Radar(3000, 3000), 0).Value;
        var refusal = await Assert.ThrowsAsync<InvalidRequestException>(
            () => fixedScene.RenderAsync(new SarRequest { Area = area, PixelSpacingMetres = 0.5 }, Token));
        Assert.Contains("frame", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheKnownShadowComesOutOfTheWholeLibrary()
    {
        // Radar 3,000 m high, far edge of a 20 m box 10,000 m away: dark from the roof's far edge at -5.98 m to 67.11 m,
        // on the curved Earth to 67.32 m.
        var parts = new SceneParts
        {
            Frame = Frame, Credits = CreditSet.None,
            Terrain = GroundGrid.Create(new TerrainLayout(-300, -300, 600, 2, 2), [0, 0, 0, 0], new VerticalDatum("test")),
        };
        parts.Solids.Add(LineTracerTests.Box(-20, 0, -15, 15, 20));
        SarImage image = await new SarImager(new FixedSceneSource(Scene.Create(parts)), options: new SarOptions { MaxDegreeOfParallelism = 2 })
            .RenderAsync(Request(200, Radar(10000, 3000)), Token);
        Assert.Equal((400, 400), (image.Grid.Rows, image.Grid.Columns));
        ReadOnlySpan<byte> middle = image.Mask.Span.Slice(200 * 400, 400);
        int first = middle.IndexOf((byte)SarPixelState.Shadow);
        int last = middle.LastIndexOf((byte)SarPixelState.Shadow);
        Assert.InRange((first * 0.5) - 100, -6.5, -5.0);
        Assert.InRange(((last + 1) * 0.5) - 100, 66.5, 67.5);
        Assert.Equal("test", image.Info.VerticalDatum);
        Assert.Contains("visual/2", image.Info.Profiles);
        Assert.Empty(image.Info.Notices);
    }

    [Fact]
    public async Task ATowerBehindTheImageStandsInItWithItsTop()
    {
        // Seen at 45 degrees, the top of a 60 m tower 10 m behind the far edge appears 50 m inside.
        SarImage with = await Render(LineTracerTests.Box(40, 46, -10, 10, 60));
        SarImage without = await Render(null);
        int column = with.Grid.Columns - 60;
        Assert.True(with.Intensity.Span[(60 * with.Grid.Columns) + column] > without.Intensity.Span[(60 * with.Grid.Columns) + column]);

        // Beside the tower nothing changes but the rounding: rays start above the highest place of the scene.
        float beside = with.Intensity.Span[column] / without.Intensity.Span[column];
        Assert.InRange(beside, 0.999, 1.001);

        static Task<SarImage> Render(Solid? tower)
        {
            var parts = new SceneParts
            {
                Frame = Frame, Credits = CreditSet.None,
                Terrain = GroundGrid.Create(new TerrainLayout(-300, -300, 600, 2, 2), [0, 0, 0, 0], new VerticalDatum("test")),
            };
            if (tower is not null)
            {
                parts.Solids.Add(tower);
            }

            return new SarImager(new FixedSceneSource(Scene.Create(parts)), options: Plain)
                .RenderAsync(Request() with { ResolutionMetres = 0 }, Token);
        }
    }

    [Fact]
    public async Task AnAircraftFlyingAtTheAreaGetsTheSameImageAndANotice()
    {
        SarImage beside = await Fly(new Velocity(0, 200, 0));
        SarImage towards = await Fly(new Velocity(200, 0, 0));
        Assert.Empty(beside.Info.Notices);
        Notice notice = Assert.Single(towards.Info.Notices);
        Assert.Equal("sar.virtual-path", notice.Code);
        Assert.Contains("90 degrees", notice.Text, StringComparison.Ordinal);
        Assert.True(beside.Intensity.Span.SequenceEqual(towards.Intensity.Span));

        static Task<SarImage> Fly(Velocity velocity) =>
            new SarImager(new Country()).RenderAsync(Request(radar: Radar(3000, 3000, velocity)), Token);
    }
}
