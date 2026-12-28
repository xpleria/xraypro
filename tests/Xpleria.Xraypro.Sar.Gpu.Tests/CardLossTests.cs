using System.Numerics;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tests.Tracing;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>When the tracer starts the card again after a failure, when it stops, and what it gives back.</summary>
public sealed class CardLossTests : IAsyncDisposable
{
    private static readonly RayGeometry Square = TestScenes.Triangles(TestScenes.Square(10, 0));
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    private readonly List<SimulatedCard> _cards = [];
    private readonly VulkanRayTracer _tracer;

    // The start with this number fails.
    private int _badStart = -1;
    private int _starts;

    public CardLossTests() => _tracer = new VulkanRayTracer(new CardSettings { ProcessorBatch = 0 }, _ => Start());

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private SimulatedCard Start()
    {
        if (Interlocked.Increment(ref _starts) == _badStart)
        {
            throw new RayTracerException("It does not start.");
        }

        var card = new SimulatedCard { Limit = 10_000 };
        _cards.Add(card);
        return card;
    }

    // Every card that was started is released once, after its scenes.
    public async ValueTask DisposeAsync()
    {
        await _tracer.DisposeAsync().AsTask().WaitAsync(Long, CancellationToken.None);
        Assert.All(_cards, card => Assert.Empty(card.Faults));
        Assert.All(_cards, card => Assert.True(card.IsDisposed));
        Assert.All(_cards, card => Assert.Equal(0, card.LiveScenes));
    }

    private async Task<IRayScene> PrepareAsync() => await _tracer.PrepareAsync(Square, Token).AsTask().WaitAsync(Long, Token);

    private static async Task TraceAsync(IRayScene scene, CancellationToken? ct = null) => await scene.TraceAsync(
        new Ray[] { new(new(8, 2, 5), 0, -Vector3.UnitZ, 100) }, new RayHit[1], RayQuery.Nearest, ct ?? Token);

    private async Task FinishAsync()
    {
        await using IRayScene scene = await PrepareAsync();
        await TraceAsync(scene);
    }

    private async Task FailAsync(CardFailure failure, int images = 1)
    {
        var scenes = new List<IRayScene>();
        for (int i = 0; i < images; i++)
        {
            scenes.Add(await PrepareAsync());
        }

        SimulatedCard card = _cards[^1];
        card.WhenTracing = () => card.Fail(failure);
        foreach (IRayScene scene in scenes)
        {
            await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(scene));
        }

        foreach (IRayScene scene in scenes)
        {
            await scene.DisposeAsync();
        }
    }

    private async Task AssertGivenUpAsync(CardFailure failure, int starts)
    {
        string expected = failure.Message() + " It has failed before and is not used again.";
        Assert.Equal(expected, _tracer.UnavailableReason);
        Assert.Equal(expected, (await Assert.ThrowsAsync<RayTracerException>(PrepareAsync)).Message);
        Assert.Equal(starts, _starts);
    }

    [Fact]
    public async Task Two_losses_in_a_row_end_the_attempts()
    {
        await FailAsync(CardFailure.Lost);
        Assert.Null(_tracer.UnavailableReason);
        await FailAsync(CardFailure.Lost);
        await AssertGivenUpAsync(CardFailure.Lost, 2);
    }

    [Fact]
    public async Task A_finished_image_clears_the_count_of_losses()
    {
        for (int i = 0; i < 5; i++)
        {
            await FailAsync(CardFailure.Lost);
            await FinishAsync();
        }

        Assert.Equal((null, 6), (_tracer.UnavailableReason, _starts));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_image_without_an_answer_or_with_a_cancelled_call_does_not_count_as_finished(bool cancelled)
    {
        await FailAsync(CardFailure.Lost);
        await using (IRayScene scene = await PrepareAsync())
        {
            if (cancelled)
            {
                await TraceAsync(scene);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TraceAsync(scene, new CancellationToken(true)));
            }
        }

        await FailAsync(CardFailure.Lost);
        await AssertGivenUpAsync(CardFailure.Lost, 2);
    }

    [Fact]
    public async Task Several_images_on_one_lost_card_count_as_one_loss()
    {
        await FailAsync(CardFailure.Lost, images: 4);
        Assert.Null(_tracer.UnavailableReason);
        await FinishAsync();
        Assert.Equal(2, _starts);
    }

    [Fact]
    public async Task An_image_that_outlives_its_lost_card_does_not_touch_the_new_one()
    {
        IRayScene old = await PrepareAsync();
        await FailAsync(CardFailure.Lost);
        await FinishAsync();
        Assert.False(_cards[0].IsDisposed);
        await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(old));
        await old.DisposeAsync();
        Assert.Equal((true, false), (_cards[0].IsDisposed, _cards[1].IsDisposed));
        Assert.Null(_tracer.UnavailableReason);
    }

    [Fact]
    public async Task A_card_that_twice_does_not_answer_is_given_up_whatever_was_finished_between()
    {
        await FailAsync(CardFailure.Silent);
        await FinishAsync();
        await FinishAsync();
        await FailAsync(CardFailure.Silent);
        await AssertGivenUpAsync(CardFailure.Silent, 2);
    }

    [Fact]
    public async Task A_card_that_does_not_start_again_counts_as_lost_again()
    {
        _badStart = 2;
        await FailAsync(CardFailure.Lost);
        await Assert.ThrowsAsync<RayTracerException>(PrepareAsync);
        await AssertGivenUpAsync(CardFailure.Lost, 2);
    }

    [Fact]
    public async Task Many_images_after_a_loss_start_the_card_once()
    {
        await FailAsync(CardFailure.Lost);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(FinishAsync, Token))).WaitAsync(Long, Token);
        Assert.Equal(2, _starts);
    }

    [Fact]
    public async Task A_lost_card_that_does_not_answer_either_is_one_failure_and_is_settled_before_the_next_start()
    {
        using var goOn = new ManualResetEventSlim();
        using var started = new SemaphoreSlim(0);
        SimulatedCard card = _cards[0];
        IRayScene first = await PrepareAsync(), second = await PrepareAsync();
        card.WhenTracing = () =>
        {
            started.Release();
            Assert.True(goOn.Wait(Long));
            card.Fail(CardFailure.Silent);
        };
        Task stalled = Task.Run(() => TraceAsync(first), Token);
        Assert.True(await started.WaitAsync(Long, Token));
        card.WhenTracing = () => card.Fail(CardFailure.Lost);
        await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(second));

        Task<IRayScene> next = PrepareAsync();
        await Task.Delay(100, Token);
        Assert.Equal((false, 1), (next.IsCompleted, _starts));

        goOn.Set();
        await Assert.ThrowsAsync<RayTracerException>(() => stalled.WaitAsync(Long, Token));
        await (await next).DisposeAsync();
        await first.DisposeAsync();
        await second.DisposeAsync();

        // It counts as a card that did not answer, no longer as a loss: two losses are needed from here.
        await FailAsync(CardFailure.Lost);
        Assert.Null(_tracer.UnavailableReason);
        await FailAsync(CardFailure.Lost);
        await AssertGivenUpAsync(CardFailure.Lost, 3);
    }

    [Fact]
    public async Task Cancelling_an_image_that_waits_for_calls_on_the_old_card_starts_no_card_and_changes_no_count()
    {
        using var goOn = new ManualResetEventSlim();
        using var started = new SemaphoreSlim(0);
        SimulatedCard card = _cards[0];
        IRayScene first = await PrepareAsync(), second = await PrepareAsync();
        card.WhenTracing = () =>
        {
            started.Release();
            Assert.True(goOn.Wait(Long));
        };
        Task stalled = Task.Run(() => TraceAsync(first), Token);
        Assert.True(await started.WaitAsync(Long, Token));
        card.WhenTracing = () => card.Fail(CardFailure.Lost);
        await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(second));

        using var stop = new CancellationTokenSource();
        Task waiting = _tracer.PrepareAsync(Square, stop.Token).AsTask();
        await Task.Delay(50, Token);
        Assert.False(waiting.IsCompleted);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Long, Token));

        // It has ended although the old call is still running.
        Assert.False(stalled.IsCompleted);
        Assert.Equal((null, 1), (_tracer.UnavailableReason, _starts));

        // The old call may still get its answer. That is not what is tested here.
        goOn.Set();
        await Record.ExceptionAsync(() => stalled.WaitAsync(Long, Token));
        Assert.True(stalled.IsCompleted);
        await first.DisposeAsync();
        await second.DisposeAsync();
        await Task.Delay(50, Token);
        Assert.Equal((null, 1), (_tracer.UnavailableReason, _starts));

        // Exactly one loss is counted: the next one is the second in a row.
        await FailAsync(CardFailure.Lost);
        await AssertGivenUpAsync(CardFailure.Lost, 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_a_failed_card_still_holds_counts_against_the_limit(bool silent)
    {
        await using var tracer = new VulkanRayTracer(new CardSettings { ProcessorBatch = 0, MaxMemoryBytes = 2000 }, _ => Start());
        SimulatedCard card = _cards[^1];
        IRayScene old = await tracer.PrepareAsync(Square, Token);
        card.WhenTracing = () => card.Fail(silent ? CardFailure.Silent : CardFailure.Lost);
        await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(old));

        // The new card starts with the first scene. The old one keeps 400 of the 2000.
        await (await tracer.PrepareAsync(Square, Token)).DisposeAsync();
        _cards[^1].Need = (1601, 400);
        await Assert.ThrowsAsync<RayTracerException>(async () => await tracer.PrepareAsync(Square, Token));
        _cards[^1].Need = (1600, 400);
        await (await tracer.PrepareAsync(Square, Token)).DisposeAsync();

        // A card that does not answer never gives its memory back.
        await old.DisposeAsync();
        _cards[^1].Need = (2000, 400);
        if (silent)
        {
            await Assert.ThrowsAsync<RayTracerException>(async () => await tracer.PrepareAsync(Square, Token));
        }
        else
        {
            await (await tracer.PrepareAsync(Square, Token)).DisposeAsync();
        }
    }

    [Fact]
    public async Task Memory_is_given_back_after_every_end()
    {
        SimulatedCard card = _cards[0];
        await using (IRayScene scene = await PrepareAsync())
        {
            Assert.Equal(400, _tracer.HeldBytes);
            card.WhenTracing = () => throw new RayTracerException("Once.");
            await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(scene));
            Assert.Equal(400, _tracer.HeldBytes);
        }

        Assert.Equal(0, _tracer.HeldBytes);
        card.WhenSending = _ => throw new RayTracerException("Refused by the driver.");
        await Assert.ThrowsAsync<RayTracerException>(PrepareAsync);
        Assert.Equal(0, _tracer.HeldBytes);

        using var stop = new CancellationTokenSource();
        card.WhenSending = _ => stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await _tracer.PrepareAsync(Square, stop.Token));
        Assert.Equal(0, _tracer.HeldBytes);

        // A scene above the limit does not reach the card.
        card.WhenSending = _ => Assert.Fail("sent");
        card.Limit = 999;
        await Assert.ThrowsAsync<RayTracerException>(PrepareAsync);
        Assert.Equal((0, null), (_tracer.HeldBytes, _tracer.UnavailableReason));
    }
}
