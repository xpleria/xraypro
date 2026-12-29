using System.Diagnostics;
using System.Numerics;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tests.Tracing;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>The contract on a card.</summary>
public sealed class CardContractTests : RayTracerContract
{
    protected override IRayTracer Tracer => TestCard.Shared;

    // Nobody can make a real card fail when asked to, so the failure is put around it.
    protected override IRayTracer FailingTracer => new FaultyRayTracer(TestCard.Shared, goodBatches: 0);
}

/// <summary>What a card does beyond the contract: the same as the processor, on larger scenes and in an image.</summary>
public sealed class CardTests(ITestOutputHelper output)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(40, false)]
    [InlineData(40, true)]
    [InlineData(400, true)]
    public async Task Card_and_processor_find_the_same_hits(int cells, bool holes)
    {
        (RayGeometry geometry, Ray[] rays) = Scene(cells, holes);
        RayHit[] expected = await TestScenes.TraceAsync(new ProcessorRayTracer(), geometry, rays);
        RayHit[] found = await TestScenes.TraceAsync(TestCard.Shared, geometry, rays);
        RayHit[] any = await TestScenes.TraceAsync(TestCard.Shared, geometry, rays, RayQuery.AnyHit);

        int other = 0, hits = 0, onlyOne = 0, apart = 0, anyDiffers = 0;
        float greatest = 0;
        for (int i = 0; i < rays.Length; i++)
        {
            hits += expected[i].IsMiss ? 0 : 1;
            anyDiffers += any[i].IsMiss != expected[i].IsMiss ? 1 : 0;
            if (found[i].IsMiss != expected[i].IsMiss)
            {
                onlyOne++;
            }
            else if (!found[i].IsMiss)
            {
                float difference = MathF.Abs(found[i].Distance - expected[i].Distance);
                greatest = MathF.Max(greatest, difference);
                apart += difference > 0.001f ? 1 : 0;
                other += found[i].PrimitiveId != expected[i].PrimitiveId ? 1 : 0;
            }
        }

        string result = $"{TestCard.Shared.DeviceName}: {geometry.Indices.Length / 3 + (2 * cells * cells)} triangles, {rays.Length} rays, "
            + $"{hits} hits; hit against miss {onlyOne}, any hit {anyDiffers}, more than 1 mm apart {apart}, greatest {greatest:E1} m, "
            + $"another triangle {other}";
        output.WriteLine(result);
        Assert.InRange(hits, rays.Length / 2, rays.Length - 1);
        Assert.True(onlyOne == 0 && anyDiffers == 0 && apart == 0 && other < 10, result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Marker_of_each_batch_comes_back_and_changes_no_hit(bool readsBack)
    {
        (RayGeometry geometry, Ray[] rays) = Scene(40, holes: true);
        var witness = new CardWitness { ReadsBack = readsBack };
        await using VulkanRayTracer tracer = TestCard.Start(new CardSettings { ProcessorBatch = 0, Witness = witness });
        RayHit[] expected = await TestScenes.TraceAsync(TestCard.Shared, geometry, rays);
        Assert.Equal(expected, await TestScenes.TraceAsync(tracer, geometry, rays));
        Assert.Equal(expected[..1000], await TestScenes.TraceAsync(tracer, geometry, rays[..1000]));
        Assert.Equal("It answers.", witness.Ask());
        Assert.True(witness.Batches >= 2);
        Assert.Empty(witness.Findings);
    }

    [Fact]
    public async Task No_ray_passes_through_the_lines_of_the_terrain_grid()
    {
        // Vulkan recommends this to the drivers but does not demand it.
        var random = new Random(13);
        HeightField field = TestScenes.Terrain(40, 40, 1, (_, _) => random.NextSingle() * 3, new(12_000, 12_000));
        Ray[] rays = [.. Enumerable.Range(0, 20_000).Select(i =>
        {
            float part = i % 4 == 0 ? 0 : random.Next(1, 8) / 8f;
            var target = new Vector3(
                12_000 + random.Next(5, 35) + (i % 4 is 1 or 3 ? part : 0), 12_000 + random.Next(5, 35) + (i % 4 is 2 or 3 ? part : 0), 0);
            Vector3 direction = (i / 4 % 3) switch
            {
                0 => -Vector3.UnitZ,
                1 => Vector3.Normalize(new(0, 0.5f, -1)),
                _ => Vector3.Normalize(new(-0.5f, 0, -1)),
            };
            return new Ray(target - (4 * direction), 0, direction, 100);
        })];

        RayHit[] hits = await TestScenes.TraceAsync(TestCard.Shared, new RayGeometry(default, default, field), rays);

        // A ray that starts below the ground looks away from it.
        Assert.All(rays.Zip(hits).Where(pair => pair.First.Origin.Z > 3.1f), pair => Assert.False(pair.Second.IsMiss));
    }

    [Fact]
    public async Task Small_image_is_the_same_as_the_processor_makes()
    {
        var clock = new CardClock();
        VulkanRayTracer card = TestCard.Start(new CardSettings { Clock = clock });
        try
        {
            var source = new FixedSceneSource(Village());
            var plain = new SarOptions { Speckle = false, NoiseFloorDecibels = null, FallBackToProcessor = false };
            SarImage expected = await new SarImager(source, options: plain).RenderAsync(Request(), Token);
            SarImage image = await new SarImager(source, options: plain, tracer: card).RenderAsync(Request(), Token);

            Assert.Equal("vulkan/1", image.Tracer);
            Assert.InRange(clock.Batches, 1, long.MaxValue);
            double[] differences = [.. Enumerable.Range(0, image.Intensity.Length)
                .Select(i => (A: image.Intensity.Span[i], B: expected.Intensity.Span[i]))
                .Where(pair => pair.A > 0 && pair.B > 0)
                .Select(pair => Math.Abs(10 * Math.Log10(pair.A / pair.B)))
                .Order()];
            double most = differences[differences.Length * 99 / 100];
            output.WriteLine($"{differences.Length} of {image.Intensity.Length} pixels, 99 % within {most:E1} dB, greatest {differences[^1]:E1} dB");

            Assert.True(image.Mask.Span.SequenceEqual(expected.Mask.Span));
            Assert.InRange(expected.Mask.Span.Count((byte)SarPixelState.Shadow), 100, expected.Mask.Length / 2);
            Assert.InRange(most, 0, 0.13);
        }
        finally
        {
            await card.DisposeAsync();
        }
    }

    [Fact]
    public async Task Card_can_be_started_and_released_many_times()
    {
        (RayGeometry geometry, Ray[] rays) = Scene(40, holes: true);
        RayHit[]? first = null;
        for (int i = 0; i < 5; i++)
        {
            await using VulkanRayTracer tracer = TestCard.Start(new CardSettings());
            RayHit[] hits = await TestScenes.TraceAsync(tracer, geometry, rays);
            Assert.Equal(first ??= hits, hits);
        }
    }

    [Fact]
    public async Task Software_card_is_refused_without_the_switch_of_the_tests()
    {
        Assert.SkipUnless(TestCard.IsSoftware, "Needs a machine whose only card is emulated in software.");
        await using var tracer = new VulkanRayTracer();
        Assert.Equal("The only graphics card is emulated in software.", tracer.UnavailableReason);
    }

    [Fact]
    public async Task Time_is_measured_by_its_parts()
    {
        var clock = new CardClock();
        (RayGeometry geometry, Ray[] rays) = Scene(400, holes: true);
        await using VulkanRayTracer tracer = TestCard.Start(new CardSettings { Clock = clock });
        await using IRayScene scene = await tracer.PrepareAsync(geometry, Token);
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 8; i++)
        {
            await scene.TraceAsync(rays, new RayHit[rays.Length], RayQuery.Nearest, Token);
        }

        long whole = Stopwatch.GetTimestamp() - start;
        Assert.Equal((8, 8 * rays.Length), (clock.Batches, clock.Rays));
        Assert.InRange(clock.Copying + clock.Waiting, 1, whole);
        Assert.InRange(clock.TracingNanoseconds, 1, (long)Stopwatch.GetElapsedTime(0, clock.Waiting).TotalNanoseconds);
        Assert.True(clock.Sending > 0 && clock.Building > 0);
        output.WriteLine($"sending {Milliseconds(clock.Sending):F1} ms, building {Milliseconds(clock.Building):F1} ms; per batch: "
            + $"copying {Milliseconds(clock.Copying) / 8:F2} ms, waiting {Milliseconds(clock.Waiting) / 8:F2} ms, "
            + $"of it tracing {clock.TracingNanoseconds / 8e6:F2} ms");

        static double Milliseconds(long ticks) => Stopwatch.GetElapsedTime(0, ticks).TotalMilliseconds;
    }

    /// <summary>Free triangles above terrain of 100 x 100 m, some of whose corners have no data.</summary>
    internal static (RayGeometry Geometry, Ray[] Rays) Scene(int cells, bool holes)
    {
        var random = new Random(3);
        Vector3[] corners = [.. Enumerable.Range(0, 600).SelectMany(_ =>
        {
            Vector3 centre = new(5 + (90 * random.NextSingle()), 5 + (90 * random.NextSingle()), 512 + (20 * random.NextSingle()));
            return new[] { centre, centre + TestScenes.Point(random, 4), centre + TestScenes.Point(random, 4) };
        })];
        float spacing = 100f / cells;
        HeightField field = TestScenes.Terrain(cells, cells, spacing, (row, column) =>
            holes && ((row * (cells + 1)) + column) % 97 == 5
                ? float.NaN
                : 500 + (5 * MathF.Sin(row * spacing / 9) * MathF.Cos(column * spacing / 7)));
        Ray[] rays = [.. Enumerable.Range(0, CardSettings.GreatestBatch).Select(_ => TestScenes.Towards(
            new(100 * random.NextSingle(), 100 * random.NextSingle(), 560 + (40 * random.NextSingle())),
            new(100 * random.NextSingle(), 100 * random.NextSingle(), 500)))];
        RayGeometry triangles = TestScenes.Triangles(corners);
        return (new RayGeometry(triangles.Vertices, triangles.Indices, field), rays);
    }

    private static readonly GeoPoint Target = new(50, 9);

    internal static SarRequest Request(double? orientation = null)
    {
        GeoPoint below = Geodesy.From(Target, 270, 3000).Point;
        var radar = new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
            null, null, DateTimeOffset.UnixEpoch);
        return new SarRequest
        {
            Area = RequestConvention.Default.ToSarArea(
                new SarInputs { CentrePoint = Target, SwathWidthMetres = 100, OrientationDegrees = orientation }, radar, 0).Value,
            PixelSpacingMetres = 0.5,
        };
    }

    /// <summary>Hills with a few boxes on them.</summary>
    internal static Scene Village()
    {
        var layout = new TerrainLayout(-400, -400, 4, 201, 201);
        var builder = new TerrainGridBuilder(layout, new VerticalDatum("test"));
        for (int row = 0; row < layout.Rows; row++)
        {
            for (int column = 0; column < layout.Columns; column++)
            {
                builder.Set(column, row, (float)(4 * Math.Sin(row / 9.0) * Math.Cos(column / 7.0)));
            }
        }

        var parts = new SceneParts
        {
            Frame = new LocalFrame(new GeoPosition(50, 9, 0, VerticalReference.MeanSeaLevel)),
            Terrain = builder.ToGround(), Credits = CreditSet.None,
        };
        for (int i = -4; i <= 4; i++)
        {
            (float x, float y) = ((i * 11) + 3, (i * 17 % 40) + 1);
            parts.Solids.Add(new Solid
            {
                Outline = [new(x, y), new(x + 8, y), new(x + 8, y + 6), new(x, y + 6)],
                Holes = [],
                BaseUpMetres = -10,
                TopUpMetres = From(10f + Math.Abs(i)),
                Roof = From(RoofShape.Flat),
                RoofHeightMetres = From(0f),
            });
        }

        return Core.Scene.Create(parts);

        static Sourced<T> From<T>(T value) => new(value, ValueOrigin.Estimated, "test", "test", null);
    }
}
