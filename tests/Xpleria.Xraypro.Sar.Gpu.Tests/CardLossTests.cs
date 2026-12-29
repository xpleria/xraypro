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

    // Two turns, also on a machine with one core: in some tests a second call must reach the card while the first one hangs.
    public CardLossTests() => _tracer = new VulkanRayTracer(
        new CardSettings { ProcessorBatch = 0, BatchesAtOnce = 2 }, _ => Start());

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

    // Every card that was started is released once, after its scenes. The scenes of one that does not answer are not touched.
    public async ValueTask DisposeAsync()
    {
        await _tracer.DisposeAsync().AsTask().WaitAsync(Long, CancellationToken.None);
        Assert.All(_cards, card => Assert.Empty(card.Faults));
        Assert.All(_cards, card => Assert.True(card.IsDisposed));
        Assert.All(_cards, card => Assert.Equal(card.Failure == CardFailure.Silent ? card.ScenesAtFailure : 0, card.LiveScenes));
    }

    private async Task<IRayScene> PrepareAsync() => await _tracer.PrepareAsync(Square, Token).AsTask().WaitAsync(Long, Token);

    private static async Task TraceAsync(IRayScene scene, CancellationToken? ct = null) => await scene.TraceAsync(
        new Ray[] { new(new(8, 2, 5), 0, -Vector3.UnitZ, 100) }, new RayHit[1], RayQuery.Nearest, ct ?? Token);

    // Releases a scene that is handed out by mistake: the end of the tracer would wait for it, and the test hang instead of fail.
    private static async Task AssertNoRoomAsync(VulkanRayTracer tracer)
    {
        var refusal = await Assert.ThrowsAsync<RayTracerException>(
            async () => await (await tracer.PrepareAsync(Square, Token)).DisposeAsync());
        Assert.Equal("The graphics card has not enough memory for the scene.", refusal.Message);
    }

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
        await _cards[0].Closed.WaitAsync(Long, Token);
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
    public async Task Second_loss_does_not_end_the_attempts_while_the_card_may_still_turn_out_not_to_answer()
    {
        await FailAsync(CardFailure.Lost);
        using var goOn = new ManualResetEventSlim();
        using var started = new SemaphoreSlim(0);
        IRayScene first = await PrepareAsync(), second = await PrepareAsync();
        SimulatedCard card = _cards[1];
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
        Assert.Null(_tracer.UnavailableReason);

        goOn.Set();
        await Assert.ThrowsAsync<RayTracerException>(() => stalled.WaitAsync(Long, Token));
        await first.DisposeAsync();
        await second.DisposeAsync();

        // One loss and one card that did not answer: neither has happened twice.
        await FinishAsync();
        Assert.Equal((null, 3), (_tracer.UnavailableReason, _starts));
    }

    [Fact]
    public async Task Driver_that_hangs_while_a_lost_card_is_closed_holds_up_no_image()
    {
        using var goOn = new ManualResetEventSlim();
        using var closing = new SemaphoreSlim(0);
        SimulatedCard old = _cards[0];
        bool isFromPool = true;
        old.WhenClosing = () =>
        {
            isFromPool = Thread.CurrentThread.IsThreadPoolThread;
            closing.Release();
            goOn.Wait(Long);
        };
        try
        {
            await FailAsync(CardFailure.Lost);
            Assert.True(await closing.WaitAsync(Long, Token));

            // Whoever disposes the tracer may block the last thread of the pool.
            Assert.False(isFromPool);
            await Task.Run(FinishAsync, Token).WaitAsync(TimeSpan.FromSeconds(10), Token);
            Assert.Equal((false, 2), (old.IsDisposed, _starts));
        }
        finally
        {
            goOn.Set();
        }

        await old.Closed.WaitAsync(Long, Token);
    }

    [Fact]
    public async Task Lost_cards_that_hang_when_they_are_closed_count_as_cards_that_do_not_answer()
    {
        string result = "ok";
        try
        {
            await LoseTwoCardsAsync();
        }
        catch (Exception exception)
        {
            result = exception.ToString();
            throw;
        }
        finally
        {
            if (Environment.GetEnvironmentVariable("XRAYPRO_PROBE") is { } folder)
            {
                string name = Path.Combine(folder, $"end-{Environment.Version.Major}-{Guid.NewGuid():N}");
                await File.WriteAllTextAsync(name + ".tmp", result, CancellationToken.None);
                File.Move(name + ".tmp", name + ".txt");
            }
        }
    }

    private static async Task LoseTwoCardsAsync()
    {
        using var goOn = new ManualResetEventSlim();
        long begin = Environment.TickCount64;
        long longestSleep = 0, longestStart = 0;
        bool isOver = false;
        var pulse = new Thread(() =>
        {
            while (!Volatile.Read(ref isOver))
            {
                long before = Environment.TickCount64;
                Thread.Sleep(10);
                long slept = Environment.TickCount64;
                Volatile.Write(ref longestSleep, Math.Max(Volatile.Read(ref longestSleep), slept - before));
                var other = new Thread(() => { }) { IsBackground = true };
                other.Start();
                other.Join();
                Volatile.Write(ref longestStart, Math.Max(Volatile.Read(ref longestStart), Environment.TickCount64 - slept));
            }
        }) { IsBackground = true };
        pulse.Start();
        var cards = new List<SimulatedCard>();
        var tracer = new VulkanRayTracer(new CardSettings { ProcessorBatch = 0, TimeLimit = TimeSpan.FromSeconds(1) }, _ =>
        {
            cards.Add(new SimulatedCard { WhenClosing = () => goOn.Wait(Long) });
            return cards[^1];
        });
        int pass = 0;
        try
        {
        for (int i = 0; i < 2; i++)
        {
            pass = i + 1;
            Assert.Null(tracer.UnavailableReason);

            // A finished image clears the count of losses, but not this one.
            await using (IRayScene good = await tracer.PrepareAsync(Square, Token))
            {
                await TraceAsync(good);
            }

            SimulatedCard card = cards[^1];
            card.WhenTracing = () => card.Fail(CardFailure.Lost);
            await using (IRayScene bad = await tracer.PrepareAsync(Square, Token))
            {
                await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(bad));
            }

            await WaitUntilAsync(() => card.Failure == CardFailure.Silent, $"card {i + 1} to be silent", tracer, cards);
        }

        await WaitUntilAsync(() => tracer.UnavailableReason is not null, "the reason", tracer, cards);
        Assert.StartsWith(CardFailure.Silent.Message(), tracer.UnavailableReason);
        await tracer.DisposeAsync().AsTask().WaitAsync(Long, Token);
        goOn.Set();
        Assert.Equal(2, cards.Count);
        }
        catch (Exception exception)
        {
            long now = Environment.TickCount64;
            string changes = string.Join(" | ", cards.ToArray().Select(card => string.Join(", ", card.Changes.ToArray())));
            throw new InvalidOperationException(
                $"PROBE pass {pass}, {now - begin} ms, began at {begin % 1000000}; the machine: longest sleep of 10 ms took {Volatile.Read(ref longestSleep)} ms, "
                + $"longest start of a thread {Volatile.Read(ref longestStart)} ms; changes: {changes}; tracer: {tracer.State}; "
                + $"error: {exception.GetType().Name} {exception.Message}");
        }
        finally
        {
            Volatile.Write(ref isOver, true);
        }

        static async Task WaitUntilAsync(Func<bool> condition, string what, VulkanRayTracer tracer, List<SimulatedCard> cards)
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int i = 0; i < 1000 && !condition(); i++)
            {
                await Task.Delay(10, Token);
            }

            if (!condition())
            {
                ThreadPool.GetAvailableThreads(out int free, out _);
                ThreadPool.GetMaxThreads(out int most, out _);
                ThreadPool.GetMinThreads(out int least, out _);
                string text = $"PROBE waited for {what}, {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalSeconds:F1} s; "
                    + $"pool: {ThreadPool.ThreadCount} threads, {most - free} busy, least {least}, queue {ThreadPool.PendingWorkItemCount}; "
                    + $"cards: {string.Join(", ", cards.Select(card => $"{card.Failure}, scenes {card.LiveScenes}, closed {card.IsDisposed}"))}; tracer: {tracer.State}";
                if (Environment.GetEnvironmentVariable("XRAYPRO_PROBE") is { } folder)
                {
                    await File.WriteAllTextAsync(Path.Combine(folder, $"probe-{Guid.NewGuid():N}.txt"), text, Token);
                }

                Assert.Fail(text);
            }
        }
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
        await AssertNoRoomAsync(tracer);
        _cards[^1].Need = (1600, 400);
        await (await tracer.PrepareAsync(Square, Token)).DisposeAsync();

        // A card that does not answer never gives its memory back.
        await old.DisposeAsync();
        _cards[^1].Need = (2000, 400);
        if (silent)
        {
            await AssertNoRoomAsync(tracer);
        }
        else
        {
            await (await tracer.PrepareAsync(Square, Token)).DisposeAsync();
        }
    }

    [Fact]
    public async Task What_a_lost_card_did_not_release_still_counts_against_the_limit()
    {
        var cards = new List<SimulatedCard>();
        await using var tracer = new VulkanRayTracer(new CardSettings { ProcessorBatch = 0, MaxMemoryBytes = 2000 }, _ =>
        {
            cards.Add(new SimulatedCard { Limit = 10_000, OwnBytes = cards.Count == 0 ? 300 : 0 });
            return cards[^1];
        });
        using var closing = new SemaphoreSlim(0);
        cards[0].WhenClosing = () =>
        {
            closing.Release();
            throw new InvalidOperationException("The driver refuses.");
        };
        await using (IRayScene old = await tracer.PrepareAsync(Square, Token))
        {
            cards[0].WhenTracing = () => cards[0].Fail(CardFailure.Lost);
            await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(old));
        }

        // Nothing tells when the tracer has noticed the refusal, which comes right after this signal.
        Assert.True(await closing.WaitAsync(Long, Token));
        await Task.Delay(200, Token);
        await (await tracer.PrepareAsync(Square, Token)).DisposeAsync();
        cards[1].Need = (1701, 400);
        await AssertNoRoomAsync(tracer);
        cards[1].Need = (1700, 400);
        await (await tracer.PrepareAsync(Square, Token)).DisposeAsync();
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
