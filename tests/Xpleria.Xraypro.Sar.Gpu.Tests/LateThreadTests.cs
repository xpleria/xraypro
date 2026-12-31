using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tests.Tracing;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>A system that starts threads late, or refuses them. Neither says anything about the card.</summary>
public sealed class LateThreadTests : IDisposable
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);
    private static readonly RayGeometry Square = TestScenes.Triangles(TestScenes.Square(10, 0));

    private readonly ManualResetEventSlim _starts = new(true);
    private readonly SemaphoreSlim _asked = new(0);
    private readonly SemaphoreSlim _refused = new(0);
    private volatile bool _refuses;
    private volatile Action? _whenRefusing;

    // Whether every new thread is late, or only one that was asked for before this was cleared.
    private volatile bool _areLate = true;

    // Holds the thread that has begun a scene, so that the next work needs another thread.
    private readonly ManualResetEventSlim _goOn = new();
    private readonly SemaphoreSlim _isSending = new(0);

    // While this is set, the held thread goes on calling the driver, so its time does not run out.
    private volatile bool _keepsCalling;
    private readonly SimulatedCard _inner = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _keepsCalling = false;
        _starts.Set();
        _goOn.Set();
    }

    private void StartThread(Thread thread)
    {
        if (_areLate && !_starts.IsSet)
        {
            _asked.Release();

            // Without a limit, or the thread could come by itself in the middle of a test. Dispose ends it at the latest.
            _starts.Wait();
        }

        if (_refuses)
        {
            _whenRefusing?.Invoke();
            _refused.Release();
            throw new InsufficientMemoryException();
        }

        thread.UnsafeStart();
    }

    private CardSettings Settings(double limit = 60) => new()
    {
        ProcessorBatch = 0,
        BatchesAtOnce = 2,
        TimeLimit = TimeSpan.FromSeconds(limit),
        StartThread = StartThread,
    };

    private static CardGeometry Geometry() => new(Square);

    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        long start = Stopwatch.GetTimestamp();
        while (!condition())
        {
            Assert.True(Stopwatch.GetElapsedTime(start) < Long, what);
            await Task.Delay(5, Token);
        }
    }

    // One thread of the card is inside the driver, and the system starts no other one.
    private async Task<(WatchedCard Card, WatchedScene Scene, Task<WatchedScene> Busy)> OccupyAsync(double limit = 60)
    {
        var card = new WatchedCard(Settings(limit), _ => _inner);

        // The helper, the one that has started the card, and the watch, which may start late. No other one is asked for yet.
        await UntilAsync(() => card.Threads == 3, "The watch is missing.");

        // From here on the card has the one thread that has started it.
        _starts.Reset();
        WatchedScene scene = await card.SendAsync(Geometry(), Token).WaitAsync(Long, Token);
        _inner.WhenSending = _ =>
        {
            _isSending.Release();
            while (_keepsCalling)
            {
                CardCall.Note();
                Thread.Sleep(20);
            }

            _goOn.Wait();
        };

        Task<WatchedScene> busy = card.SendAsync(Geometry(), Token);
        Assert.True(await _isSending.WaitAsync(Long, Token));
        return (card, scene, busy);
    }

    [Fact]
    public async Task Card_is_not_given_up_while_a_thread_is_being_started()
    {
        var settings = Settings(limit: 1) with
        {
            StartThread = thread =>
            {
                Thread.Sleep(2500);
                thread.UnsafeStart();
            },
        };
        var card = new WatchedCard(settings, _ => _inner);
        Assert.Equal((CardFailure.None, "simulated"), (card.Failure, card.Name));
        await card.SendAsync(Geometry(), Token).WaitAsync(Long, Token);
        Assert.Null(card.Hang);
        Assert.Null(await card.CloseAsync().WaitAsync(Long, Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelling_ends_the_wait_for_a_thread_and_the_work_never_begins(bool sending)
    {
        (WatchedCard card, WatchedScene scene, Task<WatchedScene> busy) = await OccupyAsync();
        var hits = new RayHit[100];
        Array.Fill(hits, new RayHit(42, 42, 42, 42));
        using var stop = new CancellationTokenSource();
        Task waiting = sending
            ? card.SendAsync(Geometry(), stop.Token)
            : card.TraceAsync(scene, new Ray[100], hits, any: false, stop.Token);
        Assert.True(await _asked.WaitAsync(Long, Token));
        Assert.False(waiting.IsCompleted);
        Assert.Equal((2, 1), (card.Running, card.Queued));

        // Nothing has let the thread start, so this can only be the cancellation.
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Long, Token));
        Assert.Equal((1, 0), (card.Running, card.Queued));

        // The thread comes now, and finds nothing to do.
        _starts.Set();
        _goOn.Set();
        await busy.WaitAsync(Long, Token);
        Assert.Null(await card.CloseAsync().WaitAsync(Long, Token));
        await UntilAsync(() => card.Threads == 0, "Threads are left.");
        Assert.Equal(0, _isSending.CurrentCount);
        Assert.Empty(_inner.Batches);
        Assert.All(hits, hit => Assert.Equal(42, hit.Distance));
    }

    [Fact]
    public async Task Work_that_waits_for_a_thread_ends_when_the_card_is_given_up()
    {
        // The driver falls silent only when the work is in the queue. Otherwise an empty queue would say nothing.
        _keepsCalling = true;
        (WatchedCard card, _, Task<WatchedScene> busy) = await OccupyAsync(limit: 5);
        Task<WatchedScene> waiting = card.SendAsync(Geometry(), Token);
        Assert.Equal(1, card.Queued);
        _keepsCalling = false;
        await Assert.ThrowsAsync<RayTracerException>(() => busy.WaitAsync(Long, Token));
        var failure = await Assert.ThrowsAsync<RayTracerException>(() => waiting.WaitAsync(Long, Token));
        Assert.Equal(CardFailure.Silent.Message(), failure.Message);
        Assert.DoesNotContain("waiting for a thread", card.Hang);
        Assert.Equal(0, card.Queued);
        await UntilAsync(() => card.Running == 0, "Work is left.");

        // The only thread hangs. Nothing of such a card is released, so closing it needs no other one.
        Assert.Null(await card.CloseAsync().WaitAsync(Long, Token));
        Assert.False(_inner.IsDisposed);
        _starts.Set();
        _goOn.Set();
        await UntilAsync(() => card.Threads == 0, "Threads are left.");
    }

    [Fact]
    public async Task Thread_that_becomes_free_takes_the_work_although_another_one_is_being_started()
    {
        (WatchedCard card, WatchedScene scene, Task<WatchedScene> busy) = await OccupyAsync();
        Task batch = card.TraceAsync(scene, new Ray[100], new RayHit[100], any: false, Token);
        Assert.True(await _asked.WaitAsync(Long, Token));
        _goOn.Set();
        await busy.WaitAsync(Long, Token);
        await batch.WaitAsync(Long, Token);
        Assert.False(_starts.IsSet);
        Assert.Null(await card.CloseAsync().WaitAsync(Long, Token));
        _starts.Set();
        await UntilAsync(() => card.Threads == 0, "Threads are left.");
    }

    [Fact]
    public async Task Refused_thread_ends_one_piece_of_work_and_neither_the_card_nor_the_helper()
    {
        (WatchedCard card, WatchedScene scene, Task<WatchedScene> busy) = await OccupyAsync();
        _refuses = true;
        _starts.Set();
        var refusal = await Assert.ThrowsAsync<RayTracerException>(() => card.SendAsync(Geometry(), Token).WaitAsync(Long, Token));
        Assert.Equal("The system has no thread for the graphics card.", refusal.Message);
        Assert.IsType<NoThreadException>(refusal.InnerException);

        // A release is not refused, or the memory of the scene would stay taken.
        Task release = card.ReleaseAsync(scene);
        await Task.Delay(50, Token);
        Assert.False(release.IsCompleted);
        Assert.Equal((CardFailure.None, 2), (card.Failure, card.Running));

        _refuses = false;
        await card.ReadLimitAsync(0).WaitAsync(Long, Token);
        await release.WaitAsync(Long, Token);
        _goOn.Set();
        await card.ReleaseAsync(await busy.WaitAsync(Long, Token)).WaitAsync(Long, Token);
        Assert.Null(await card.CloseAsync().WaitAsync(Long, Token));
        Assert.Equal(0, _inner.LiveScenes);
        Assert.Empty(_inner.Faults);
    }

    [Fact]
    public async Task Refused_threads_are_not_counted_when_the_tracer_starts_its_card()
    {
        _refuses = true;
        await using var tracer = new VulkanRayTracer(Settings(), _ => _inner);
        for (int i = 0; i < 4; i++)
        {
            Assert.Null(tracer.UnavailableReason);
            var refusal = await Assert.ThrowsAsync<RayTracerException>(
                () => tracer.PrepareAsync(Square, Token).AsTask().WaitAsync(Long, Token));
            Assert.Equal("The system has no thread for the graphics card.", refusal.Message);
        }

        _refuses = false;
        await using IRayScene scene = await tracer.PrepareAsync(Square, Token).AsTask().WaitAsync(Long, Token);
        await scene.TraceAsync(new Ray[] { new(new(8, 2, 5), 0, -Vector3.UnitZ, 100) }, new RayHit[1], RayQuery.Nearest, Token);
    }

    // The first card hangs in a scene while the system is starting another thread for it.
    [Fact]
    public async Task Neither_images_nor_the_end_of_the_tracer_wait_for_a_late_thread_of_a_failed_card()
    {
        SimulatedCard? hung = null;
        using var isHanging = new SemaphoreSlim(0);
        var settings = Settings(limit: 1);
        var tracer = new VulkanRayTracer(settings, _ => hung is null ? hung = new SimulatedCard() : _inner);
        hung!.WhenSending = _ =>
        {
            isHanging.Release();
            _goOn.Wait(Long);
        };
        _starts.Reset();
        Task<IRayScene> first = tracer.PrepareAsync(Square, Token).AsTask(), second = tracer.PrepareAsync(Square, Token).AsTask();
        Assert.True(await isHanging.WaitAsync(Long, Token));
        Assert.True(await _asked.WaitAsync(Long, Token));
        await Assert.ThrowsAsync<RayTracerException>(() => first.WaitAsync(Long, Token));
        await Assert.ThrowsAsync<RayTracerException>(() => second.WaitAsync(Long, Token));

        // The second card gets its first thread; only that of the failed one is still missing.
        _areLate = false;
        for (int i = 0; i < 3; i++)
        {
            await using IRayScene scene = await tracer.PrepareAsync(Square, Token).AsTask().WaitAsync(Long, Token);
            await scene.TraceAsync(new Ray[] { new(new(8, 2, 5), 0, -Vector3.UnitZ, 100) }, new RayHit[1], RayQuery.Nearest, Token);
        }

        await tracer.DisposeAsync().AsTask().WaitAsync(Long, Token);
        Assert.False(_starts.IsSet);
        Assert.Equal((false, true), (hung.IsDisposed, _inner.IsDisposed));
        Assert.Empty(_inner.Faults);
    }

    [Fact]
    public async Task Work_that_was_cancelled_before_it_was_handed_over_never_begins()
    {
        int begun = 0;
        _inner.WhenSending = _ => Interlocked.Increment(ref begun);
        var card = new WatchedCard(Settings(), _ => _inner);
        for (int i = 0; i < 5000; i++)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => card.SendAsync(Geometry(), new CancellationToken(true)));
        }

        Assert.Null(await card.CloseAsync().WaitAsync(Long, Token));
        Assert.Equal(0, begun);
    }

    // Only what was cancelled leaves the queue, and the threads still find the rest.
    [Fact]
    public async Task Cancelled_work_leaves_the_queue_and_the_rest_is_done()
    {
        (WatchedCard card, _, Task<WatchedScene> busy) = await OccupyAsync();
        using var stop = new CancellationTokenSource();
        var cancelled = new List<Task>();
        var others = new List<Task>();
        for (int i = 0; i < 50; i++)
        {
            cancelled.Add(card.MeasureAsync(Geometry(), stop.Token));
            others.Add(card.ReadLimitAsync(0));
        }

        Assert.Equal(100, card.Queued);
        await stop.CancelAsync();
        Assert.Equal(50, card.Queued);
        Assert.All(others, one => Assert.False(one.IsCompleted));
        foreach (Task one in cancelled)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => one.WaitAsync(Long, Token));
        }

        _starts.Set();
        await Task.WhenAll(others).WaitAsync(Long, Token);
        _goOn.Set();
        await busy.WaitAsync(Long, Token);
        Assert.Null(await card.CloseAsync().WaitAsync(Long, Token));
        await UntilAsync(() => card.Threads == 0, "Threads are left.");
    }

    [Fact]
    public async Task Work_that_is_dropped_before_it_is_handed_over_never_gets_into_the_queue()
    {
        var threads = new CardThreads(StartThread);
        _starts.Reset();
        int done = 0;
        var dropped = new CardThreads.Work(() => Interlocked.Increment(ref done), null);
        threads.Drop(dropped);
        threads.Run(dropped);
        Assert.Equal(0, threads.Queued);
        threads.Run(new(() => Interlocked.Increment(ref done), null));
        Assert.Equal(1, threads.Queued);
        _starts.Set();
        await UntilAsync(() => Volatile.Read(ref done) == 1 && threads.Queued == 0, "Work was lost.");
        threads.Close();
        await UntilAsync(() => threads.Living == 0, "Threads are left.");
        Assert.Equal(1, done);
    }

    [Fact]
    public async Task Work_that_waited_while_the_card_was_lost_never_begins()
    {
        (WatchedCard card, _, Task<WatchedScene> busy) = await OccupyAsync();
        Task<long> waiting = card.ReadLimitAsync(0);
        Assert.True(await _asked.WaitAsync(Long, Token));
        Assert.Throws<RayTracerException>(() => _inner.Fail(CardFailure.Lost));

        // The other call has not ended yet, so nobody has noticed the loss when the thread comes.
        _starts.Set();
        var failure = await Assert.ThrowsAsync<RayTracerException>(() => waiting.WaitAsync(Long, Token));
        Assert.Equal(CardFailure.Lost.Message(), failure.Message);
        _goOn.Set();
        await Task.WhenAny(busy).WaitAsync(Long, Token);
        _ = busy.Exception;
        await card.CloseAsync().WaitAsync(Long, Token);
    }

    [Fact]
    public async Task Card_is_closed_also_if_the_system_refuses_every_other_thread()
    {
        (WatchedCard card, _, Task<WatchedScene> busy) = await OccupyAsync();
        using var isRefusing = new SemaphoreSlim(0);
        int threads = 0;
        _whenRefusing = () =>
        {
            // Not an older request: with the closing in the queue, this refusal decides on it.
            if (card.Queued > 0)
            {
                Volatile.Write(ref threads, card.Threads);
                isRefusing.Release();
            }
        };
        _refuses = true;
        _starts.Set();
        Task<Exception?>? closing = null;
        int asked = 0;
        bool isDecided = false;

        // The helper, the busy one and the watch. One that was asked for earlier has been refused.
        await UntilAsync(() => card.Threads == 3, "A thread is missing.");
        card.WhenQuiet = () =>
        {
            // On the only thread, which stays busy until the helper was refused another one for the closing.
            // Only once: the helper comes here too, and may do so before the first closing is noted.
            if (Interlocked.Exchange(ref asked, 1) == 0)
            {
                closing = card.CloseAsync();

                // The refused thread counts until the helper has decided, in the same step, what is refused with it.
                isDecided = isRefusing.Wait(Long) && SpinWait.SpinUntil(() => card.Threads < Volatile.Read(ref threads), Long);
            }
        };
        _goOn.Set();
        await busy.WaitAsync(Long, Token);
        await UntilAsync(() => closing is not null, "The card is not being closed.");
        Assert.Null(await closing!.WaitAsync(Long, Token));
        Assert.True(isDecided);
        Assert.True(_inner.IsDisposed);
        await UntilAsync(() => card.Threads == 0, "Threads are left.");
    }

    [Fact]
    public async Task Thread_that_comes_during_the_cancellation_does_not_begin_the_work()
    {
        (WatchedCard card, _, Task<WatchedScene> busy) = await OccupyAsync();
        using var stop = new CancellationTokenSource();
        Task<WatchedScene> waiting = card.SendAsync(Geometry(), stop.Token);
        Assert.True(await _asked.WaitAsync(Long, Token));

        // The last one to register is told first. The card does not know of the cancellation yet when the thread comes.
        // So if the call ends in here, that thread has ended it.
        bool hasEnded = false;
        using CancellationTokenRegistration first = stop.Token.Register(() =>
        {
            _starts.Set();
            // Shorter than the first thread is held, or that one could end the call instead.
            hasEnded = ((IAsyncResult)waiting).AsyncWaitHandle.WaitOne(Long / 2);
        });
        stop.Cancel();
        Assert.True(hasEnded);
        Assert.Equal(0, _isSending.CurrentCount);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Long, Token));
        _goOn.Set();
        await busy.WaitAsync(Long, Token);
        Assert.Null(await card.CloseAsync().WaitAsync(Long, Token));
    }

    [Fact]
    public async Task Context_of_the_application_never_reaches_the_threads_of_the_card()
    {
        int changes = 0;
        var local = new AsyncLocal<int>(_ =>
        {
            if (Thread.CurrentThread.Name?.StartsWith("Xraypro", StringComparison.Ordinal) == true)
            {
                Interlocked.Increment(ref changes);
            }
        })
        {
            Value = 7,
        };
        int sending = -1, closing = -1;
        _inner.WhenSending = _ => sending = local.Value;
        _inner.WhenClosing = () => closing = local.Value;
        var card = new WatchedCard(Settings(), _ => _inner);
        await card.SendAsync(Geometry(), Token).WaitAsync(Long, Token);
        Assert.Null(await card.CloseAsync().WaitAsync(Long, Token));
        Assert.Equal((7, 0, 0, 0), (local.Value, sending, closing, changes));
    }

    [Fact]
    public async Task Context_of_whoever_waits_for_the_end_is_not_called_by_a_thread_of_the_card()
    {
        _inner.WhenClosing = () => _goOn.Wait(Long);
        var tracer = new VulkanRayTracer(Settings(), _ => _inner);
        var context = new NamingContext();
        SynchronizationContext? before = SynchronizationContext.Current;
        Task end;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            end = EndAsync();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }

        Assert.False(end.IsCompleted);
        _goOn.Set();
        await end.WaitAsync(Long, Token);
        Assert.False(Assert.Single(context.Callers)?.StartsWith("Xraypro", StringComparison.Ordinal) ?? false);

#pragma warning disable CA2007 // The context is what this is about.
        async Task EndAsync() => await tracer.DisposeAsync();
#pragma warning restore CA2007
    }

    /// <summary>Keeps the names of the threads that call it.</summary>
    private sealed class NamingContext : SynchronizationContext
    {
        public ConcurrentQueue<string?> Callers { get; } = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            Callers.Enqueue(Thread.CurrentThread.Name);
            ThreadPool.QueueUserWorkItem(_ => d(state));
        }
    }

    [Fact]
    public async Task Scene_that_waits_for_memory_is_told_that_a_thread_is_missing()
    {
        (WatchedCard card, _, Task<WatchedScene> busy) = await OccupyAsync();
        _refuses = true;
        _starts.Set();
        var failure = await Assert.ThrowsAsync<RayTracerException>(
            () => new CardAccount(card, Settings()).ReserveAsync(new CardNeed(1), Token).WaitAsync(Long, Token));
        Assert.Equal("The system has no thread for the graphics card.", failure.Message);
        _goOn.Set();
        await busy.WaitAsync(Long, Token);
        Assert.Null(await card.CloseAsync().WaitAsync(Long, Token));
    }

    [Fact]
    public async Task Many_cards_one_after_the_other_leave_no_threads()
    {
        var cards = new List<WatchedCard>();
        for (int i = 0; i < 30; i++)
        {
            var card = new WatchedCard(Settings(), _ => new SimulatedCard());
            Assert.InRange(card.Threads, 2, 3);
            await Task.WhenAll(card.ReadLimitAsync(0), card.ReadLimitAsync(0), card.ReadLimitAsync(0)).WaitAsync(Long, Token);
            Assert.Null(await card.CloseAsync().WaitAsync(Long, Token));
            cards.Add(card);

            // Also if the card does not start.
            Assert.Throws<RayTracerException>(() => new WatchedCard(Settings(), _ => throw new RayTracerException("It does not start.")));
        }

        await UntilAsync(() => cards.Sum(card => card.Threads) == 0, "Threads are left.");
    }

    [Fact]
    public async Task Work_is_begun_or_cancelled_but_never_both()
    {
        int begun = 0, cancelled = 0;
        for (int i = 0; i < 5000; i++)
        {
            var call = new CardCall(null, hasTurn: false, _ => { });
            using var both = new Barrier(2);
            bool isBegun = false;
            Task work = Task.Run(() =>
            {
                both.SignalAndWait();
                isBegun = call.TryBegin();
            }, Token);
            both.SignalAndWait(Token);
            bool isCancelled = call.TryCancel();
            await work;
            Assert.NotEqual(isBegun, isCancelled);
            (begun, cancelled) = (begun + (isBegun ? 1 : 0), cancelled + (isCancelled ? 1 : 0));
        }

        Assert.Equal(5000, begun + cancelled);
    }

    // Threads come late or not at all, and work comes from many sides. Each piece is done or refused, exactly once.
    [Fact]
    public async Task No_work_is_lost_or_done_twice()
    {
        const int Count = 20_000;
        int asked = 0;
        var threads = new CardThreads(thread =>
        {
            int number = Interlocked.Increment(ref asked);
            if (number % 3 == 0)
            {
                throw new InsufficientMemoryException();
            }

            Thread.Sleep(number % 5);
            thread.UnsafeStart();
        });
        var ends = new int[Count];
        var gate = new ConcurrentDictionary<int, bool>();
        await Parallel.ForAsync(0, Count, Token, (i, _) =>
        {
            void End(bool isDone)
            {
                Interlocked.Increment(ref ends[i]);
                gate[i] = isDone;
                if (i % 500 == 0)
                {
                    Thread.Sleep(2);
                }
            }

            threads.Run(new(() => End(true), i % 7 == 0 ? null : _ => End(false)));
            return ValueTask.CompletedTask;
        });
        await UntilAsync(() => gate.Count == Count, "Work was lost.");
        threads.Close();
        await UntilAsync(() => threads.Living == 0, "Threads are left.");
        Assert.All(ends, end => Assert.Equal(1, end));

        // What must not be refused was done.
        Assert.All(gate.Where(end => end.Key % 7 == 0), end => Assert.True(end.Value));
    }
}

internal static class WatchedCardClosing
{
    /// <summary>Closes the card; ends with the failure or null.</summary>
    public static Task<Exception?> CloseAsync(this WatchedCard card)
    {
        var closed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        card.Close(closed.SetResult);
        return closed.Task;
    }
}
