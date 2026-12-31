using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tests.Tracing;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>The start of a new card after a loss, which has a thread of its own.</summary>
public sealed class NewStartTests : IDisposable
{
    private const string Own = "Xraypro graphics card start";
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);
    private static readonly RayGeometry Square = TestScenes.Triangles(TestScenes.Square(10, 0));

    private readonly ConcurrentQueue<Thread> _threads = new();
    private readonly ConcurrentQueue<SimulatedCard> _cards = new();

    // Holds the system before it starts the thread, or the driver inside the start.
    private readonly ManualResetEventSlim _system = new(true);
    private readonly ManualResetEventSlim _driver = new(true);
    private readonly SemaphoreSlim _isHeld = new(0);
    private volatile string? _refused;
    private volatile Exception? _failure;

    // Instead of telling those who wait.
    private volatile Action? _insteadOfTelling;
    private int _attempts;

    // Called instead of starting the thread for the start.
    private volatile Action<Thread>? _instead;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _system.Set();
        _driver.Set();
    }

    private int Starts => _threads.Count(thread => thread.Name == Own);

    // For whoever blocks a thread of the pool afterwards. What follows a signal goes into the queue of the thread that gives
    // it, and while the shared queue is not empty, no other thread looks there. So another piece of work gives it.
    private void SignalHeld() => ThreadPool.UnsafeQueueUserWorkItem(_ => _isHeld.Release(), null);

    private void StartThread(Thread thread)
    {
        if (thread.Name == Own && !_system.IsSet)
        {
            SignalHeld();
            _system.Wait(Long);
        }

        if (thread.Name == _refused)
        {
            throw new InsufficientMemoryException();
        }

        _threads.Enqueue(thread);
        if (thread.Name == Own && _instead is { } instead)
        {
            instead(thread);
        }
        else
        {
            thread.UnsafeStart();
        }
    }

    private SimulatedCard StartCard()
    {
        Interlocked.Increment(ref _attempts);
        if (!_driver.IsSet)
        {
            _isHeld.Release();

            // Without a limit, or the start could go on by itself in the middle of a test. Dispose ends it at the latest.
            _driver.Wait();
        }

        if (_failure is { } failure)
        {
            throw failure;
        }

        var card = new SimulatedCard();
        _cards.Enqueue(card);
        return card;
    }

    private VulkanRayTracer Start(TimeSpan limit) => new(
        new CardSettings
        {
            ProcessorBatch = 0, TimeLimit = limit, StartThread = StartThread, LookInterval = TimeSpan.FromMilliseconds(100), Tell = Tell,
        },
        _ => StartCard());

    private void Tell(TaskCompletionSource told)
    {
        if (_insteadOfTelling is { } instead)
        {
            instead();
        }
        else
        {
            told.SetResult();
        }
    }

    // A tracer whose first card is lost and closed. The next start is held if that is asked for.
    private async Task<VulkanRayTracer> LoseAsync(bool? holdsDriver = null)
    {
        // So long that a held start is never given up during a test.
        VulkanRayTracer tracer = Start(TimeSpan.FromMinutes(10));
        SimulatedCard card = Assert.Single(_cards);
        IRayScene scene = await tracer.PrepareAsync(Square, Token);
        card.WhenTracing = () => card.Fail(CardFailure.Lost);
        await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(scene));
        await scene.DisposeAsync();
        await card.Closed.WaitAsync(Long, Token);
        if (holdsDriver is { } driver)
        {
            (driver ? _driver : _system).Reset();
        }

        return tracer;
    }

    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        long start = Stopwatch.GetTimestamp();
        while (!condition())
        {
            Assert.True(Stopwatch.GetElapsedTime(start) < Long, what);
            await Task.Delay(5, Token);
        }
    }

    // A thread that the pool has ended in the meantime has no priority any more, and has nothing left to do either.
    private static bool HasPriorityBack(Thread thread)
    {
        try
        {
            return thread.Priority == ThreadPriority.Normal;
        }
        catch (ThreadStateException)
        {
            return true;
        }
    }

    private void GoOn()
    {
        _system.Set();
        _driver.Set();
    }

    private static async Task TraceAsync(IRayScene scene) => await scene.TraceAsync(
        new Ray[] { new(new(8, 2, 5), 0, -Vector3.UnitZ, 100) }, new RayHit[1], RayQuery.Nearest, Token);

    // Everything is closed, and no thread that was started for the cards is left.
    private async Task AssertNothingIsLeftAsync(VulkanRayTracer tracer)
    {
        await tracer.DisposeAsync().AsTask().WaitAsync(Long, Token);
        Assert.All(_cards, card => Assert.True(card.IsDisposed));
        Assert.All(_cards, card => Assert.Equal((0, 0), (card.LiveScenes, card.Faults.Count)));
        await UntilAsync(() => _threads.All(thread => thread.ThreadState.HasFlag(System.Threading.ThreadState.Stopped)), "Threads are left.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Many_images_wait_for_one_start_and_each_can_be_cancelled(bool holdsDriver)
    {
        VulkanRayTracer tracer = await LoseAsync(holdsDriver);
        using var stop = new CancellationTokenSource();

        // The one that asks for the start is among those that are cancelled.
        Task<IRayScene> first = tracer.PrepareAsync(Square, stop.Token).AsTask();
        Assert.True(await _isHeld.WaitAsync(Long, Token));
        Task<IRayScene>[] cancelled = [first, .. Enumerable.Range(0, 20).Select(_ => tracer.PrepareAsync(Square, stop.Token).AsTask())];
        Task<IRayScene>[] others = [.. Enumerable.Range(0, 20).Select(_ => tracer.PrepareAsync(Square, Token).AsTask())];
        await stop.CancelAsync();
        foreach (Task<IRayScene> image in cancelled)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => image.WaitAsync(Long, Token));
        }

        // Nothing has let the start go on, so this can only be the cancellation.
        Assert.All(others, image => Assert.False(image.IsCompleted));
        Assert.Equal((holdsDriver ? 1 : 0, 1), (Starts, _cards.Count));

        GoOn();
        foreach (IRayScene scene in await Task.WhenAll(others).WaitAsync(Long, Token))
        {
            await TraceAsync(scene);
            await scene.DisposeAsync();
        }

        Assert.Equal((1, 2), (Starts, _cards.Count));
        await AssertNothingIsLeftAsync(tracer);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Start_for_which_nobody_waits_any_more_ends_cleanly(bool holdsDriver, bool isUsedAgain)
    {
        VulkanRayTracer tracer = await LoseAsync(holdsDriver);
        using var stop = new CancellationTokenSource();
        Task<IRayScene> only = tracer.PrepareAsync(Square, stop.Token).AsTask();
        Assert.True(await _isHeld.WaitAsync(Long, Token));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => only.WaitAsync(Long, Token));

        if (isUsedAgain)
        {
            Task<IRayScene> next = tracer.PrepareAsync(Square, Token).AsTask();
            GoOn();
            await using IRayScene scene = await next.WaitAsync(Long, Token);
            await TraceAsync(scene);
        }

        GoOn();
        await UntilAsync(() => _cards.Count == 2, "The start has not gone on.");
        await AssertNothingIsLeftAsync(tracer);
        Assert.Equal((1, 2), (Starts, _cards.Count));
    }

    [Fact]
    public async Task End_of_the_tracer_waits_for_a_start_that_has_begun_and_closes_the_card()
    {
        VulkanRayTracer tracer = await LoseAsync(holdsDriver: true);
        Task<IRayScene> image = tracer.PrepareAsync(Square, Token).AsTask();
        Assert.True(await _isHeld.WaitAsync(Long, Token));
        Task end = tracer.DisposeAsync().AsTask();
        await Task.Delay(50, Token);
        Assert.False(end.IsCompleted);

        GoOn();
        await end.WaitAsync(Long, Token);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => image.WaitAsync(Long, Token));
        await AssertNothingIsLeftAsync(tracer);
        Assert.Equal(2, _cards.Count);
    }

    // Whoever disposes may hold the last thread of the pool, and the start may be waiting for one.
    [Fact]
    public async Task End_of_the_tracer_does_not_wait_for_a_start_that_has_not_begun()
    {
        VulkanRayTracer tracer = await LoseAsync(holdsDriver: false);
        Task<IRayScene> image = tracer.PrepareAsync(Square, Token).AsTask();
        Assert.True(await _isHeld.WaitAsync(Long, Token));
        await tracer.DisposeAsync().AsTask().WaitAsync(Long, Token);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => image.WaitAsync(Long, Token));
        Assert.False(_system.IsSet);
        Assert.Equal(0, Starts);

        // The thread comes now, and starts nothing.
        GoOn();
        await UntilAsync(() => Starts == 1, "The thread has not come.");
        await AssertNothingIsLeftAsync(tracer);
        Assert.Single(_cards);
    }

    [Fact]
    public async Task Refused_thread_is_told_to_every_image_that_waits()
    {
        VulkanRayTracer tracer = await LoseAsync(holdsDriver: false);
        Task<IRayScene>[] images = [.. Enumerable.Range(0, 10).Select(_ => tracer.PrepareAsync(Square, Token).AsTask())];
        Assert.True(await _isHeld.WaitAsync(Long, Token));
        _refused = Own;
        _system.Set();
        foreach (Task<IRayScene> image in images)
        {
            var failure = await Assert.ThrowsAsync<RayTracerException>(() => image.WaitAsync(Long, Token));
            Assert.IsType<NoThreadException>(failure.InnerException);
        }

        Assert.Null(tracer.UnavailableReason);
        await AssertNothingIsLeftAsync(tracer);
        Assert.Single(_cards);
    }

    // A failure that is reported although the thread runs, and a thread that runs although its failure was reported before.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Start_is_taken_by_its_thread_or_by_the_refusal_but_never_by_both(bool threadIsFirst)
    {
        VulkanRayTracer tracer = await LoseAsync(threadIsFirst ? true : null);
        Thread? late = null, pool = null;
        int told = 0;
        var isInDriver = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _instead = thread =>
        {
            if (threadIsFirst)
            {
                pool = Thread.CurrentThread;

                // The pool sets it back when the work is over, and before the thread does anything else.
                pool.Priority = ThreadPriority.AboveNormal;

                // The new thread is held in the driver, so only the refusal could tell anybody anything.
                _insteadOfTelling = () => Interlocked.Increment(ref told);
                thread.UnsafeStart();
                isInDriver.SetResult(_isHeld.Wait(Long));
            }
            else
            {
                late = thread;
            }

            throw new InsufficientMemoryException();
        };
        Task<IRayScene> image = tracer.PrepareAsync(Square, Token).AsTask();
        if (threadIsFirst)
        {
            Assert.True(await isInDriver.Task.WaitAsync(Long, Token));

            // The refusal must not be told to the image.
            await UntilAsync(() => HasPriorityBack(pool!), "The refusal is not over.");
            Assert.Equal(0, told);
            Assert.False(image.IsCompleted);
            _insteadOfTelling = null;
            _driver.Set();
            await using IRayScene scene = await image.WaitAsync(Long, Token);
            await TraceAsync(scene);
        }
        else
        {
            await Assert.ThrowsAsync<RayTracerException>(() => image.WaitAsync(Long, Token));

            // Beside the next start, which it must not end.
            _instead = null;
            _driver.Reset();
            Task<IRayScene> next = tracer.PrepareAsync(Square, Token).AsTask();
            Assert.True(await _isHeld.WaitAsync(Long, Token));
            late!.UnsafeStart();
            Assert.True(late.Join(Long));
            Assert.False(next.IsCompleted);
            _driver.Set();
            await using IRayScene scene = await next.WaitAsync(Long, Token);
            await TraceAsync(scene);
        }

        Assert.Equal(2, _cards.Count);
        await AssertNothingIsLeftAsync(tracer);
    }

    [Fact]
    public async Task Context_of_the_image_does_not_go_along()
    {
        VulkanRayTracer tracer = await LoseAsync();
        var local = new AsyncLocal<int> { Value = 7 };
        int seen = -1;
        _instead = thread =>
        {
            seen = local.Value;
            thread.UnsafeStart();
        };
        await using (IRayScene scene = await tracer.PrepareAsync(Square, Token).AsTask().WaitAsync(Long, Token))
        {
            Assert.Equal((7, 0), (local.Value, seen));
        }

        await AssertNothingIsLeftAsync(tracer);
    }

    // Once the thread for the start itself, once the first thread of the new card.
    [Theory]
    [InlineData(Own)]
    [InlineData("Xraypro graphics card")]
    public async Task Refused_thread_is_told_to_the_images_and_not_counted(string refused)
    {
        VulkanRayTracer tracer = await LoseAsync();
        _refused = refused;
        for (int i = 0; i < 4; i++)
        {
            var failure = await Assert.ThrowsAsync<RayTracerException>(
                () => tracer.PrepareAsync(Square, Token).AsTask().WaitAsync(Long, Token));
            Assert.Equal("The system has no thread for the graphics card.", failure.Message);
            Assert.IsType<NoThreadException>(failure.InnerException);
            Assert.Null(tracer.UnavailableReason);
        }

        _refused = null;
        await using (IRayScene scene = await tracer.PrepareAsync(Square, Token).AsTask().WaitAsync(Long, Token))
        {
            await TraceAsync(scene);
        }

        await AssertNothingIsLeftAsync(tracer);
    }

    // .NET leaves some out if the system refuses a thread while it tells them.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Image_that_is_not_told_of_the_end_of_a_start_finds_it(bool fails, bool throws)
    {
        VulkanRayTracer tracer = await LoseAsync(holdsDriver: true);
        Task<IRayScene>[] images = [.. Enumerable.Range(0, 5).Select(_ => tracer.PrepareAsync(Square, Token).AsTask())];
        Assert.True(await _isHeld.WaitAsync(Long, Token));
        _insteadOfTelling = () => _ = throws ? throw new InsufficientMemoryException() : 0;
        _failure = fails ? new InvalidOperationException("Not expected.") : null;
        GoOn();
        foreach (Task<IRayScene> image in images)
        {
            if (fails)
            {
                Assert.Equal("Not expected.", (await Assert.ThrowsAsync<InvalidOperationException>(() => image.WaitAsync(Long, Token))).Message);
            }
            else
            {
                await using IRayScene scene = await image.WaitAsync(Long, Token);
                await TraceAsync(scene);
            }
        }

        // Looking starts no further card.
        Assert.Equal((1, fails ? 1 : 2), (Starts, _cards.Count));
        await AssertNothingIsLeftAsync(tracer);
    }

    [Fact]
    public async Task Image_that_is_not_told_of_the_last_call_on_a_lost_card_finds_it()
    {
        VulkanRayTracer tracer = Start(TimeSpan.FromSeconds(60));
        SimulatedCard card = Assert.Single(_cards);
        using var goesOn = new ManualResetEventSlim();
        using var isSending = new SemaphoreSlim(0);
        IRayScene scene = await tracer.PrepareAsync(Square, Token);
        card.WhenSending = _ =>
        {
            isSending.Release();
            goesOn.Wait(Long);
        };
        Task<IRayScene> last = tracer.PrepareAsync(Square, Token).AsTask();
        Assert.True(await isSending.WaitAsync(Long, Token));
        card.WhenTracing = () => card.Fail(CardFailure.Lost);
        await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(scene));
        await scene.DisposeAsync();

        Task<IRayScene> next = tracer.PrepareAsync(Square, Token).AsTask();
        await Task.Delay(50, Token);
        Assert.Equal((false, 0), (next.IsCompleted, Starts));
        _insteadOfTelling = () => { };
        goesOn.Set();
        await Assert.ThrowsAsync<RayTracerException>(() => last.WaitAsync(Long, Token));
        await using (IRayScene again = await next.WaitAsync(Long, Token))
        {
            await TraceAsync(again);
        }

        Assert.Equal((1, 2), (Starts, _cards.Count));
        await AssertNothingIsLeftAsync(tracer);
    }

    // The pool may need long to start a thread for the message. Whoever needs the tracer meanwhile must get on.
    [Fact]
    public async Task Telling_the_images_holds_up_nobody_else()
    {
        VulkanRayTracer tracer = Start(TimeSpan.FromSeconds(60));
        SimulatedCard card = Assert.Single(_cards);
        IRayScene scene = await tracer.PrepareAsync(Square, Token);
        card.WhenTracing = () => card.Fail(CardFailure.Lost);
        using var goesOn = new ManualResetEventSlim();
        _insteadOfTelling = () =>
        {
            SignalHeld();
            goesOn.Wait(TimeSpan.FromMinutes(2));
        };
        Task failing = Task.Run(() => TraceAsync(scene), Token);
        try
        {
            Assert.True(await _isHeld.WaitAsync(Long, Token));
            Assert.Null(await Task.Run(() => tracer.UnavailableReason, Token).WaitAsync(Long, Token));
        }
        finally
        {
            _insteadOfTelling = null;
            goesOn.Set();
        }

        await Assert.ThrowsAsync<RayTracerException>(() => failing.WaitAsync(Long, Token));
        await scene.DisposeAsync();
        await AssertNothingIsLeftAsync(tracer);
    }

    // A card that fails while nobody uses it: the next image notices it, tells of it and starts the new card.
    [Fact]
    public async Task Telling_the_images_does_not_hold_up_the_new_start()
    {
        VulkanRayTracer tracer = Start(TimeSpan.FromSeconds(60));
        SimulatedCard old = Assert.Single(_cards);
        Assert.Throws<RayTracerException>(() => old.Fail(CardFailure.Lost));
        using var goesOn = new ManualResetEventSlim();
        using var isTelling = new ManualResetEventSlim();

        // The thread that closes the old card tells the images too. It must not be first, or nobody else is held up.
        var isInTime = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        old.WhenClosing = () => isInTime.TrySetResult(isTelling.Wait(Long));
        bool hasGoneOn = false;
        _insteadOfTelling = () =>
        {
            isTelling.Set();
            SignalHeld();
            goesOn.Wait(TimeSpan.FromMinutes(2));
            Volatile.Write(ref hasGoneOn, true);
        };
        Task<IRayScene> image = Task.Run(() => tracer.PrepareAsync(Square, Token).AsTask(), Token);
        try
        {
            Assert.True(await _isHeld.WaitAsync(Long, Token));
            await UntilAsync(() => Starts == 1 && _cards.Count == 2, "the new card was not started");

            // Started while the images were still being told, not after the hold had run out.
            Assert.False(Volatile.Read(ref hasGoneOn));
            Assert.True(await isInTime.Task.WaitAsync(Long, Token));
        }
        finally
        {
            _insteadOfTelling = null;
            goesOn.Set();
        }

        await using (IRayScene scene = await image.WaitAsync(Long, Token))
        {
            await TraceAsync(scene);
        }

        await AssertNothingIsLeftAsync(tracer);
    }

    // What is registered last is called first, so the failure is there before the wait learns that it was cancelled.
    [Fact]
    public async Task Cancelled_wait_says_so_also_if_the_start_fails_at_the_same_time()
    {
        var ending = new Ending(new CardSettings { LookInterval = Timeout.InfiniteTimeSpan, Tell = _ => { } });
        using var source = new CancellationTokenSource();
        Task wait = ending.WaitAsync(source.Token);
        await using CancellationTokenRegistration end = source.Token.Register(() => ending.Note(new InvalidOperationException()));
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait.WaitAsync(Long, Token));
        Assert.True(ending.HasEnded);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ending.WaitAsync(Token));
    }

    // One start is too slow, and it is the second time that the driver does not answer: once in use, once here.
    [Fact]
    public async Task Reason_after_a_new_start_that_hangs_speaks_of_the_start()
    {
        VulkanRayTracer tracer = Start(TimeSpan.FromSeconds(1));
        SimulatedCard card = Assert.Single(_cards);
        IRayScene scene = await tracer.PrepareAsync(Square, Token);
        card.WhenTracing = () => card.Fail(CardFailure.Silent);
        await Assert.ThrowsAsync<RayTracerException>(() => TraceAsync(scene));
        await scene.DisposeAsync();
        _driver.Reset();
        var failure = await Assert.ThrowsAsync<RayTracerException>(
            () => tracer.PrepareAsync(Square, Token).AsTask().WaitAsync(Long, Token));
        Assert.Equal(
            "The graphics card has failed, did not start again and is not used again. "
            + "Reason: The driver did not answer during the start, or did not release everything after it.",
            failure.Message);
        Assert.Equal((failure.Message, 2), (tracer.UnavailableReason, _attempts));
        GoOn();
        await tracer.DisposeAsync().AsTask().WaitAsync(Long, Token);
    }

    // The first start only takes too long, as beside a program that keeps the driver busy. After it there is no suitable card.
    // The limit is not shorter, because a busy machine can hold up a later attempt too, which would then count as too slow.
    [Fact]
    public async Task Reason_after_a_slow_start_is_that_there_is_no_card()
    {
        _driver.Reset();
        VulkanRayTracer tracer = await Task.Run(() => Start(TimeSpan.FromSeconds(3)), Token).WaitAsync(Long, Token);
        Assert.Null(tracer.UnavailableReason);
        _failure = new RayTracerException("No card here.");
        GoOn();
        var failure = await Assert.ThrowsAsync<RayTracerException>(
            () => tracer.PrepareAsync(Square, Token).AsTask().WaitAsync(Long, Token));
        Assert.Equal("No suitable graphics card was found, and none is looked for again. Reason: No card here.", failure.Message);
        Assert.Equal((failure.Message, 3), (tracer.UnavailableReason, _attempts));

        // Nothing is tried once more.
        await Assert.ThrowsAsync<RayTracerException>(() => tracer.PrepareAsync(Square, Token).AsTask());
        Assert.Equal(3, _attempts);
        await AssertNothingIsLeftAsync(tracer);
        Assert.Empty(_cards);
    }

    // Without a catch on that thread the process would end.
    [Fact]
    public async Task Unexpected_failure_of_the_start_reaches_the_image_and_is_counted()
    {
        VulkanRayTracer tracer = await LoseAsync();
        _failure = new InvalidOperationException("Not expected.");
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => tracer.PrepareAsync(Square, Token).AsTask().WaitAsync(Long, Token));
        Assert.Equal("Not expected.", failure.Message);
        Assert.NotNull(tracer.UnavailableReason);
        await AssertNothingIsLeftAsync(tracer);
    }
}
