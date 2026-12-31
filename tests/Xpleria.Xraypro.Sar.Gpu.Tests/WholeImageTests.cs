using System.Runtime.InteropServices;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>Whole images with a simulated card that works or fails.</summary>
public sealed class WholeImageTests
{
    private const string FallBack = "sar.tracer-fallback";

    private static readonly FixedSceneSource Village = new(CardTests.Village());

    private readonly SimulatedCard _card = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private VulkanRayTracer Start() => new(new CardSettings { ProcessorBatch = 0 }, _ => _card);

    private static SarImager Imager(IRayTracer? tracer, bool fallsBack = true) =>
        new(Village, options: new SarOptions { MaxDegreeOfParallelism = 1, FallBackToProcessor = fallsBack }, tracer: tracer);

    // Fails at the given batch; 0 means while the scene is sent.
    private void FailAt(int batch, CardFailure failure)
    {
        int traced = 0;
        _card.WhenSending = _ =>
        {
            if (batch == 0)
            {
                _card.Fail(failure);
            }
        };
        _card.WhenTracing = () =>
        {
            if (++traced == batch)
            {
                _card.Fail(failure);
            }
        };
    }

    private static void AssertSame(SarImage expected, SarImage image)
    {
        // In every bit; as numbers, 0 and -0 would be the same.
        Assert.True(MemoryMarshal.AsBytes(expected.Intensity.Span).SequenceEqual(MemoryMarshal.AsBytes(image.Intensity.Span)));
        Assert.True(expected.Mask.Span.SequenceEqual(image.Mask.Span));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(30.0)]
    public async Task Image_names_the_card_that_made_it(double? orientation)
    {
        SarImage expected = await Imager(null).RenderAsync(CardTests.Request(orientation), Token);
        Assert.Equal("processor/1", expected.Tracer);
        await using (VulkanRayTracer tracer = Start())
        {
            SarImage image = await Imager(tracer).RenderAsync(CardTests.Request(orientation), Token);
            Assert.Equal("vulkan/1", image.Tracer);
            Assert.Contains("vulkan/1", image.Info.Profiles);
            Assert.DoesNotContain(image.Info.Notices, notice => notice.Code == FallBack);

            // The simulated card computes like the processor.
            AssertSame(expected, image);
        }

        Assert.NotEmpty(_card.Batches);
        Assert.Empty(_card.Faults);
    }

    [Theory]
    [InlineData(0, false, null)]
    [InlineData(0, true, null)]
    [InlineData(1, false, null)]
    [InlineData(6, false, null)]
    [InlineData(6, true, null)]
    [InlineData(6, false, 30.0)]
    public async Task Processor_makes_the_whole_image_if_the_card_fails(int batch, bool silent, double? orientation)
    {
        CardFailure failure = silent ? CardFailure.Silent : CardFailure.Lost;
        SarImage expected = await Imager(null).RenderAsync(CardTests.Request(orientation), Token);
        FailAt(batch, failure);
        await using (VulkanRayTracer tracer = Start())
        {
            SarImage image = await Imager(tracer).RenderAsync(CardTests.Request(orientation), Token);
            Assert.Equal("processor/1", image.Tracer);
            Assert.Contains("processor/1", image.Info.Profiles);
            Assert.DoesNotContain("vulkan/1", image.Info.Profiles);
            Notice notice = Assert.Single(image.Info.Notices, notice => notice.Code == FallBack);
            Assert.Equal($"The processor made the image, because vulkan/1 failed: {failure.Message()}", notice.Text);
            AssertSame(expected, image);
        }

        Assert.Empty(_card.Faults);
    }

    // The last batch is answered, but the card is given up before the image has the answer. No later batch notices it.
    [Fact]
    public async Task Processor_makes_the_image_if_the_last_answer_is_refused()
    {
        SarImage expected = await Imager(null).RenderAsync(CardTests.Request(), Token);
        await using (VulkanRayTracer tracer = Start())
        {
            Assert.Equal("vulkan/1", (await Imager(tracer).RenderAsync(CardTests.Request(), Token)).Tracer);
            int left = _card.Batches.Count;
            _card.WhenAnswered = () =>
            {
                if (--left == 0)
                {
                    _card.GiveUp();
                }
            };
            SarImage image = await Imager(tracer).RenderAsync(CardTests.Request(), Token);
            Assert.Equal(0, left);
            Assert.Equal("processor/1", image.Tracer);
            Notice notice = Assert.Single(image.Info.Notices, notice => notice.Code == FallBack);
            Assert.Equal($"The processor made the image, because vulkan/1 failed: {CardFailure.Silent.Message()}", notice.Text);
            AssertSame(expected, image);
        }

        Assert.Empty(_card.Faults);
    }

    // With the real way to the card down to the driver, which reports success each time.
    [Theory]
    [InlineData(Loss.Answer, 1)]
    [InlineData(Loss.Half, 3)]
    [InlineData(Loss.Work, 3)]
    public async Task Processor_makes_the_image_if_an_answer_is_incomplete(Loss loss, int batch)
    {
        SarImage expected = await Imager(null).RenderAsync(CardTests.Request(), Token);
        using var driver = new SimulatedDriver();
        int answered = 0, kept;
        driver.WhenAnswering = () => ++answered == batch ? loss : Loss.None;
        await using (var tracer = new VulkanRayTracer(
            new CardSettings { ProcessorBatch = 0, BatchesAtOnce = 1, StartThread = driver.StartThread },
            settings => new VulkanCard(driver.Load, null, settings)))
        {
            SarImage image = await Imager(tracer).RenderAsync(CardTests.Request(), Token);
            Assert.Equal(batch, answered);
            Assert.Equal("processor/1", image.Tracer);
            Notice notice = Assert.Single(image.Info.Notices, notice => notice.Code == FallBack);
            Assert.Equal(
                "The processor made the image, because vulkan/1 failed: The graphics card gave an incomplete answer.", notice.Text);
            AssertSame(expected, image);

            // The next image gets a new card. Of the first one nothing is released, of the second one everything.
            kept = driver.KeepAll();
            Assert.Null(tracer.UnavailableReason);
            Assert.Equal("vulkan/1", (await Imager(tracer).RenderAsync(CardTests.Request(), Token)).Tracer);
        }

        Assert.Equal(kept, driver.Live);
        Assert.Empty(driver.Faults);
    }

    // Refused before anything is sent, or by the driver although there seemed to be room.
    [Theory]
    [InlineData(false, "The graphics card has not enough memory for the scene.")]
    [InlineData(true, "The graphics card has not enough memory.")]
    public async Task Processor_makes_the_image_if_the_card_has_no_memory_for_it(bool byDriver, string reason)
    {
        SarImage expected = await Imager(null).RenderAsync(CardTests.Request(), Token);
        await using (VulkanRayTracer tracer = Start())
        {
            if (byDriver)
            {
                _card.WhenSending = _ => throw new RayTracerException(reason);
            }
            else
            {
                _card.Limit = 500;
            }

            SarImage image = await Imager(tracer).RenderAsync(CardTests.Request(), Token);
            Assert.Equal("processor/1", image.Tracer);
            Notice notice = Assert.Single(image.Info.Notices, notice => notice.Code == FallBack);
            Assert.Equal($"The processor made the image, because vulkan/1 failed: {reason}", notice.Text);
            AssertSame(expected, image);

            // The card has not failed and makes the next image that has room.
            Assert.Null(tracer.UnavailableReason);
            _card.Limit = long.MaxValue;
            _card.WhenSending = _ => { };
            Assert.Equal("vulkan/1", (await Imager(tracer).RenderAsync(CardTests.Request(), Token)).Tracer);
        }

        Assert.Empty(_card.Faults);
    }

    // The invalid ray is on the way to the card only, because the processor refuses it too in checked builds.
    [Fact]
    public async Task Processor_makes_the_image_if_a_ray_is_invalid()
    {
        SarImage expected = await Imager(null).RenderAsync(CardTests.Request(), Token);
        int cards = 0;
        await using (var tracer = new VulkanRayTracer(new CardSettings { ProcessorBatch = 0 }, _ =>
        {
            cards++;
            return _card;
        }))
        {
            var spoiled = new OneInvalidRay(tracer, 6);
            SarImage image = await Imager(spoiled).RenderAsync(CardTests.Request(), Token);
            Assert.Equal((6, 5), (spoiled.Batches, _card.Batches.Count));
            Assert.Equal("processor/1", image.Tracer);
            Notice notice = Assert.Single(image.Info.Notices, notice => notice.Code == FallBack);
            Assert.Equal(
                "The processor made the image, because vulkan/1 failed: An invalid ray was not sent to the graphics card.",
                notice.Text);
            AssertSame(expected, image);

            // The same card makes the next image.
            Assert.Null(tracer.UnavailableReason);
            image = await Imager(spoiled).RenderAsync(CardTests.Request(), Token);
            Assert.Equal(("vulkan/1", 1), (image.Tracer, cards));
            Assert.Equal(spoiled.Batches - 1, _card.Batches.Count);
            Assert.DoesNotContain(image.Info.Notices, notice => notice.Code == FallBack);
            AssertSame(expected, image);
        }

        Assert.Empty(_card.Faults);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task Image_fails_if_the_processor_may_not_take_over(int batch)
    {
        FailAt(batch, CardFailure.Lost);
        await using VulkanRayTracer tracer = Start();
        await Assert.ThrowsAsync<RayTracerException>(
            () => Imager(tracer, fallsBack: false).RenderAsync(CardTests.Request(), Token));
    }

    [Fact]
    public async Task Streamed_image_starts_again_before_its_first_row()
    {
        FailAt(1, CardFailure.Lost);
        await using VulkanRayTracer tracer = Start();
        var sink = new Rows();
        ProductInfo info = await Imager(tracer).RenderAsync(CardTests.Request(), sink, Token);
        Assert.Equal((1, 1, 0), (sink.Begun, sink.Completed, sink.Aborted));
        Assert.Equal("processor/1", sink.Header!.Tracer);
        Assert.Contains(sink.Header.Notices, notice => notice.Code == FallBack);
        Assert.Contains(info.Notices, notice => notice.Code == FallBack);
        Assert.Equal(Enumerable.Range(0, sink.Header.Rows), sink.Seen);
    }

    [Fact]
    public async Task Streamed_image_fails_after_its_first_row()
    {
        await using VulkanRayTracer tracer = Start();
        var sink = new Rows();
        _card.WhenTracing = () =>
        {
            if (sink.HasRows)
            {
                _card.Fail(CardFailure.Lost);
            }
        };

        // Reflections can reach far back, so with them no row is finished before all have been traced. Without them the last
        // of the four blocks waits until the first has been handed over.
        var imager = new SarImager(
            Village, options: new SarOptions { MaxDegreeOfParallelism = 1, MaxReflectionMetres = 0 }, tracer: tracer);
        await Assert.ThrowsAsync<RayTracerException>(() => imager.RenderAsync(CardTests.Request(), sink, Token));
        Assert.Equal((1, 0, 1), (sink.Begun, sink.Completed, sink.Aborted));
        Assert.Equal("vulkan/1", sink.Header!.Tracer);
        Assert.InRange(sink.Seen.Count, 1, sink.Header.Rows - 1);
    }

    // Makes the last ray of one batch invalid.
    private sealed class OneInvalidRay(IRayTracer inner, int batch) : IRayTracer
    {
        public int Spoiled => batch;

        public int Batches { get; private set; }

        public string Name => inner.Name;

        public async ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct) =>
            new Scene(this, await inner.PrepareAsync(geometry, ct));

        private sealed class Scene(OneInvalidRay owner, IRayScene inner) : IRayScene
        {
            public int PreferredBatchSize => inner.PreferredBatchSize;

            public long SizeBytes => inner.SizeBytes;

            public ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct)
            {
                if (++owner.Batches == owner.Spoiled)
                {
                    Ray[] copy = rays.ToArray();
                    copy[^1] = new Ray(copy[^1].Origin, copy[^1].MinimumDistance, copy[^1].Direction, float.NaN);
                    rays = copy;
                }

                return inner.TraceAsync(rays, hits, query, ct);
            }

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }

    private sealed class Rows : ISarImageSink
    {
        private volatile bool _hasRows;

        public SarImageHeader? Header { get; private set; }

        public List<int> Seen { get; } = [];

        // Read by the threads that trace.
        public bool HasRows => _hasRows;

        public int Begun { get; private set; }

        public int Completed { get; private set; }

        public int Aborted { get; private set; }

        public ValueTask BeginAsync(SarImageHeader header, CancellationToken ct)
        {
            Begun++;
            Header = header;
            return default;
        }

        public ValueTask WriteRowsAsync(int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct)
        {
            Seen.AddRange(Enumerable.Range(firstRow, intensity.Length / Header!.Columns));
            _hasRows = true;
            return default;
        }

        public ValueTask CompleteAsync(ProductInfo info, CancellationToken ct)
        {
            Completed++;
            return default;
        }

        public ValueTask AbortAsync(Exception reason)
        {
            Aborted++;
            return default;
        }
    }
}
