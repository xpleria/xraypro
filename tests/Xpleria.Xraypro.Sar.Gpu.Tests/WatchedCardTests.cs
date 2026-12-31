using System.Runtime.CompilerServices;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tests.Tracing;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>Moments that the tests with a hanging driver meet only by luck.</summary>
public sealed class WatchedCardTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static CardGeometry Geometry() => new(TestScenes.Triangles(TestScenes.Square(10, 0)));

    [Fact]
    public void Work_that_was_cancelled_before_its_thread_came_is_not_begun()
    {
        Exception? told = null;
        var call = new CardCall(null, hasTurn: false, exception => told = exception);

        // The wait for a thread is not the driver's fault, however long it is.
        Assert.True(call.IsWaiting);
        Assert.False(call.TryGiveUp(TimeSpan.Zero));
        Assert.True(call.TryCancel());
        Assert.False(call.TryCancel());
        call.Fail(new OperationCanceledException());
        Assert.IsType<OperationCanceledException>(told);
        Assert.False(call.TryBegin());
        Assert.False(call.TryEnd());
    }

    [Fact]
    public void Thread_that_comes_back_too_late_gets_into_no_further_call()
    {
        var call = new CardCall(null, hasTurn: false, _ => { });
        int calls = 0;
        Assert.True(call.TryBegin());
        Assert.Throws<RayTracerException>(() => call.Do(() =>
        {
            CardCall.Note("first", 1);
            calls++;
            Assert.True(call.TryGiveUp(TimeSpan.Zero));
            CardCall.Note("second", 2);
            return calls++;
        }));
        Assert.Equal(1, calls);
        Assert.StartsWith("first, line 1", call.ToString());
        Assert.False(call.TryEnd());
    }

    [Fact]
    public void Work_that_has_ended_is_not_given_up()
    {
        var call = new CardCall(null, hasTurn: false, _ => { });
        Assert.True(call.TryBegin());
        Assert.Equal(7, call.Do(() => 7));
        Assert.True(call.TryEnd());
        Assert.False(call.TryGiveUp(TimeSpan.Zero));
    }

    [Fact]
    public async Task Card_that_is_being_closed_waits_for_running_work_and_takes_no_more()
    {
        using var goOn = new ManualResetEventSlim();
        using var started = new SemaphoreSlim(0);
        var inner = new SimulatedCard();
        var card = new WatchedCard(new CardSettings(), _ => inner);
        inner.WhenSending = _ =>
        {
            started.Release();
            goOn.Wait(Long);
        };
        Task<WatchedScene> sending = card.SendAsync(Geometry(), Token);
        Assert.True(await started.WaitAsync(Long, Token));
        Task<Exception?> closing = card.CloseAsync();

        // Work is refused from the moment on in which the closing has begun.
        for (int i = 0; i < 1000 && await Record.ExceptionAsync(() => card.ReadLimitAsync(0)) is null; i++)
        {
            await Task.Delay(5, Token);
        }

        var refusal = await Assert.ThrowsAsync<RayTracerException>(() => card.ReadLimitAsync(0));
        Assert.Equal("The graphics card is being closed.", refusal.Message);
        Assert.False(closing.IsCompleted);
        Assert.False(inner.IsDisposed);
        goOn.Set();
        await sending.WaitAsync(Long, Token);
        await closing.WaitAsync(Long, Token);
        Assert.True(inner.IsDisposed);
        Assert.Null(await closing);
    }

    // An application may keep every thread of the pool busy, for example with waiting for the end of a tracer.
    [Fact]
    public async Task Watch_needs_no_thread_of_the_pool()
    {
        using var goOn = new ManualResetEventSlim();
        var isOfPool = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inner = new SimulatedCard { WhenSending = _ => goOn.Wait(Long) };
        var card = new WatchedCard(new CardSettings { TimeLimit = TimeSpan.FromSeconds(1) }, _ => inner)
        {
            // The one that gives the work up calls this.
            WhenQuiet = () => isOfPool.TrySetResult(Thread.CurrentThread.IsThreadPoolThread),
        };
        await Assert.ThrowsAsync<RayTracerException>(() => card.SendAsync(Geometry(), Token).WaitAsync(Long, Token));
        Assert.Equal(CardFailure.Silent, card.Failure);
        Assert.False(await isOfPool.Task.WaitAsync(Long, Token));
        Assert.Null(await card.CloseAsync().WaitAsync(Long, Token));
        goOn.Set();
    }

    [Fact]
    public async Task Card_that_hangs_after_an_incomplete_answer_keeps_the_first_reason()
    {
        using var goOn = new ManualResetEventSlim();
        using var started = new SemaphoreSlim(0);
        var inner = new SimulatedCard();
        var card = new WatchedCard(new CardSettings { BatchesAtOnce = 2, TimeLimit = TimeSpan.FromSeconds(1) }, _ => inner);
        WatchedScene scene = await card.SendAsync(Geometry(), Token);
        inner.WhenTracing = () =>
        {
            started.Release();
            goOn.Wait(Long);
        };
        Task hanging = card.TraceAsync(scene, new Ray[100], new RayHit[100], any: false, Token);
        Assert.True(await started.WaitAsync(Long, Token));
        inner.WhenTracing = () => inner.Fail(CardFailure.Incomplete);
        await Assert.ThrowsAsync<RayTracerException>(() => card.TraceAsync(scene, new Ray[100], new RayHit[100], any: false, Token));
        await Assert.ThrowsAsync<RayTracerException>(() => hanging.WaitAsync(Long, Token));
        Assert.NotNull(card.Hang);
        Assert.Equal(CardFailure.Incomplete, card.Failure);
        goOn.Set();
        Assert.Null(await card.CloseAsync().WaitAsync(Long, Token));
    }

    [Fact]
    public async Task Answer_that_comes_after_the_card_was_given_up_is_not_used()
    {
        var inner = new SimulatedCard();
        var card = new WatchedCard(new CardSettings(), _ => inner);
        WatchedScene scene = await card.SendAsync(Geometry(), Token);
        await card.TraceAsync(scene, new Ray[100], new RayHit[100], any: false, Token);

        // Another batch hangs meanwhile. This one still gets its answer.
        inner.WhenAnswered = inner.GiveUp;
        await Assert.ThrowsAsync<RayTracerException>(() => card.TraceAsync(scene, new Ray[100], new RayHit[100], any: false, Token));
        Assert.Null(await card.CloseAsync().WaitAsync(Long, Token));
    }

    [Fact]
    public void Release_that_fails_gives_the_card_up_and_ends_the_releasing()
    {
        var card = new SimulatedCard();
        var released = new List<int>();
        var owned = new Owned(card);
        owned.Add(() => released.Add(1));
        owned.Add(() => throw new InvalidOperationException("The driver refuses."));
        owned.Add(() => released.Add(3));
        owned.Dispose();
        Assert.Equal([3], released);
        Assert.Equal(CardFailure.Silent, card.Failure);
    }

    // The start fails, and then the driver refuses a release as well. Nobody but the watch knows what is left.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_a_failed_start_could_not_release_still_counts(bool noMemory)
    {
        var inner = new SimulatedCard { OwnBytes = 500 };
        var card = new WatchedCard(new CardSettings(), _ =>
        {
            CardCall.NoteStart(inner);
            inner.GiveUp();
            throw noMemory ? new InsufficientMemoryException() : new RayTracerException("The start failed.");
        });
        Assert.Equal(CardFailure.Silent, card.Failure);
        Assert.Equal(500, card.TakenBytes);
        Assert.NotNull(card.Hang);
        Assert.Null(await card.CloseAsync().WaitAsync(Long, Token));
    }

    [Fact]
    public void Failed_start_that_released_everything_is_only_reported()
    {
        var inner = new SimulatedCard { OwnBytes = 500 };
        var failure = Assert.Throws<RayTracerException>(() => new WatchedCard(new CardSettings(), _ =>
        {
            CardCall.NoteStart(inner);
            throw new RayTracerException("The start failed.");
        }));
        Assert.Equal("The start failed.", failure.Message);
    }

    [Fact]
    public async Task Card_whose_start_hung_is_closed_without_touching_it()
    {
        using var goOn = new ManualResetEventSlim();
        var inner = new SimulatedCard { WhenClosing = () => goOn.Wait(Long) };
        var card = new WatchedCard(new CardSettings { TimeLimit = TimeSpan.FromSeconds(1) }, _ =>
        {
            CardCall.NoteStart(inner);
            goOn.Wait(Long);
            return inner;
        });
        Assert.Equal(CardFailure.Silent, card.Failure);
        Assert.Null(await card.CloseAsync().WaitAsync(TimeSpan.FromSeconds(15), Token));
        Assert.False(inner.IsDisposed);
        goOn.Set();
    }

    // The thread that hangs keeps the batch for ever.
    [Fact]
    public void Batch_that_was_taken_back_does_not_keep_the_memory_of_the_caller()
    {
        (WeakReference rays, WeakReference hits) = Lend(out RayBatch batch);
        GC.Collect();
        Assert.False(rays.IsAlive);
        Assert.False(hits.IsAlive);
        Assert.Equal(100, batch.Count);
        Assert.Throws<OperationCanceledException>(() => batch.CopyRaysTo(new Ray[100]));

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (WeakReference, WeakReference) Lend(out RayBatch batch)
        {
            var rays = new Ray[100];
            var hits = new RayHit[100];
            batch = new RayBatch(rays, hits);
            batch.TakeBack();
            return (new WeakReference(rays), new WeakReference(hits));
        }
    }

    // Checks the simulated driver itself: it must tell the scene that is being worked on from another one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Release_during_a_batch_is_a_fault_only_for_the_scene_of_the_batch(bool isOwn)
    {
        using var driver = new SimulatedDriver();
        using var goOn = new ManualResetEventSlim();
        using var waits = new ManualResetEventSlim();
        var card = new VulkanCard(driver.Load, null, new CardSettings { BatchesAtOnce = 1 });
        ICardScene scene = card.Send(Geometry(), Token), other = card.Send(Geometry(), Token);
        driver.WhenWaiting = () =>
        {
            waits.Set();
            goOn.Wait(Long);
            return Silk.NET.Vulkan.Result.Success;
        };
        Task batch = Task.Factory.StartNew(
            () => card.Trace(scene, new RayBatch(new Ray[100], new RayHit[100]), any: false),
            Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.True(waits.Wait(Long, Token));
        Assert.Empty(driver.Faults);
        (isOwn ? scene : other).Dispose();

        // Two trees, their buffer, its memory and the semaphore.
        Assert.Equal(isOwn ? 5 : 0, driver.Faults.Count(fault => fault.EndsWith("while the card may still use it", StringComparison.Ordinal)));
        goOn.Set();
        await batch.WaitAsync(Long, Token);
        (isOwn ? other : scene).Dispose();
        card.Dispose();
        Assert.Equal(0, driver.Live);
    }

    [Fact]
    public async Task Hang_while_work_is_handed_over_keeps_no_other_thread()
    {
        using var driver = new SimulatedDriver();
        var card = new VulkanCard(driver.Load, null, new CardSettings { BatchesAtOnce = 4 });
        ICardScene scene = card.Send(Geometry(), Token);
        int calls = 0;
        driver.WhenSubmitting = () =>
        {
            Interlocked.Increment(ref calls);
            driver.GoOn.Wait(Long);
            return Silk.NET.Vulkan.Result.Success;
        };

        // The simulated card has two queues, so two of the four hang in the driver and two wait for them.
        Task[] batches = [.. Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(
            () => card.Trace(scene, new RayBatch(new Ray[100], new RayHit[100]), any: false),
            Token, TaskCreationOptions.LongRunning, TaskScheduler.Default))];
        for (int i = 0; i < 1000 && Volatile.Read(ref calls) < 2; i++)
        {
            await Task.Delay(5, Token);
        }

        await Task.Delay(50, Token);
        Assert.Equal(2, calls);
        card.GiveUp();
        for (int i = 0; i < 1000 && batches.Count(batch => batch.IsCompleted) < 2; i++)
        {
            await Task.Delay(5, Token);
        }

        Assert.Equal(2, batches.Count(batch => batch.IsFaulted));
        driver.GoOn.Set();
        await Assert.ThrowsAsync<RayTracerException>(() => Task.WhenAll(batches).WaitAsync(Long, Token));
        Assert.Equal(2, calls);
    }
}
