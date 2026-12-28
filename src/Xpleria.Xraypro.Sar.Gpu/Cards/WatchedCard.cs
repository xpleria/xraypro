using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>
/// A card whose driver may hang in any call. All work on it is done by threads of its own, and whoever waits for them does
/// so for a limited time: a thread that has made no new call of the driver for <see cref="CardSettings.TimeLimit"/> is given
/// up, and the card with it. Nothing of such a card is used or released again, except by the thread that hangs, if its call
/// comes back after all.
/// </summary>
/// <remarks>
/// Waiting can be cancelled. The work then goes on without anybody waiting, but still counts in <see cref="Running"/> and is
/// still given up after the time limit.
/// </remarks>
internal sealed class WatchedCard
{
    private readonly CardThreads _threads = new();
    private readonly SemaphoreSlim _turns;
    private readonly TimeSpan _limit;
    private readonly TimeSpan _interval;
    private readonly Timer _watch;

    private readonly Lock _gate = new();
    private readonly List<CardCall> _calls = [];
    private volatile int _running;
    private volatile bool _isGivenUp;
    private volatile ICard? _card;
    private volatile string? _hang;

    // Set when the card is being closed. From then on it takes no more work.
    private TaskCompletionSource? _drained;

    /// <summary>Starts the card. If the driver hangs, this returns after the time limit with a card that has failed.</summary>
    /// <exception cref="RayTracerException">There is no suitable card, or it does not start.</exception>
    public WatchedCard(CardSettings settings, Func<CardSettings, ICard> start)
    {
        _turns = new SemaphoreSlim(settings.BatchesAtOnce);
        _limit = settings.TimeLimit;
        _interval = TimeSpan.FromMilliseconds(Math.Clamp(_limit.TotalMilliseconds / 20, 10, 500));
        _watch = new Timer(_ => Look(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        try
        {
            ICard card = BeginAsync(() => start(settings)).GetAwaiter().GetResult();
            (_card, Name, OwnBytes) = (card, card.Name, card.OwnBytes);
        }
        catch (Exception exception)
        {
            End();
            if (!_isGivenUp || exception is not RayTracerException)
            {
                throw;
            }
        }
    }

    /// <summary>The card and its driver; null if the driver hung at the start.</summary>
    public string? Name { get; }

    /// <summary>See <see cref="ICard.OwnBytes"/>.</summary>
    public long OwnBytes { get; }

    /// <summary>See <see cref="ICard.TakenBytes"/>.</summary>
    public long TakenBytes => _card?.TakenBytes ?? 0;

    public CardFailure Failure => _isGivenUp ? CardFailure.Silent : _card?.Failure ?? CardFailure.None;

    /// <summary>What every thread was in when the card was given up, longest first; null if that has not happened.</summary>
    public string? Hang => _hang;

    /// <summary>For the search only: the state of the card and every open call with its time.</summary>
    public string State
    {
        get
        {
            lock (_gate)
            {
                return $"{Failure}, given up {_isGivenUp}, closing {_drained is not null}, hang [{_hang}], open [{string.Join("; ", _calls)}]";
            }
        }
    }

    /// <summary>Pieces of work that have not ended, also those that nobody waits for any more.</summary>
    public int Running => _running;

    /// <summary>Called on any thread whenever <see cref="Running"/> has become 0.</summary>
    public Action WhenQuiet { get; set; } = () => { };

    /// <summary>See <see cref="ICard.ReadLimit"/>.</summary>
    public Task<long> ReadLimitAsync(long earlier) => BeginAsync(() => _card!.ReadLimit(earlier));

    /// <summary>See <see cref="ICard.Measure"/>.</summary>
    public Task<CardNeed> MeasureAsync(CardGeometry geometry) => BeginAsync(() => _card!.Measure(geometry));

    /// <summary>See <see cref="ICard.Send"/>. Whoever does not wait for the end must still release the scene.</summary>
    public Task<WatchedScene> SendAsync(CardGeometry geometry, CancellationToken ct) =>
        BeginAsync(() => new WatchedScene(_card!.Send(geometry, ct)));

    /// <summary>
    /// Waits for a turn and answers a batch. After the end, also after a cancellation, nobody touches the caller's memory.
    /// </summary>
    public async Task TraceAsync(
        WatchedScene scene, ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, bool any, CancellationToken ct)
    {
        await _turns.WaitAsync(ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested || Failure != CardFailure.None)
        {
            _turns.Release();
            ct.ThrowIfCancellationRequested();
            Failure.ThrowIfFailed();
        }

        var batch = new RayBatch(rays, hits);
        Task answer = BeginAsync(
            () =>
            {
                _card!.Trace(scene.Inner, batch, any);
                return true;
            },
            scene, hasTurn: true);
        try
        {
            await answer.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            batch.TakeBack();
        }
    }

    /// <summary>Releases a scene as soon as its last batch has ended. Of a card that does not answer nothing is released.</summary>
    public async Task ReleaseAsync(WatchedScene scene)
    {
        Task unused;
        lock (_gate)
        {
            unused = scene.Unused();
        }

        await unused.ConfigureAwait(false);
        if (Failure == CardFailure.Silent)
        {
            return;
        }

        try
        {
            await BeginAsync(() =>
            {
                scene.Inner.Dispose();
                return true;
            }).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Nobody who waits here can do anything about it. If the driver hung, the card has failed, and what it holds is
            // counted there.
        }
    }

    /// <summary>
    /// Takes no more work, waits for what is running, and closes the card. The calling thread waits. Of a card that does not
    /// answer nothing is released.
    /// </summary>
    public void Close()
    {
        try
        {
            var drained = new TaskCompletionSource();
            lock (_gate)
            {
                _drained = drained;
                if (_running == 0)
                {
                    drained.SetResult();
                }
            }

            // Each piece of work ends within the limit or is given up.
            drained.Task.GetAwaiter().GetResult();
            BeginAsync(
                () =>
                {
                    _card?.Dispose();
                    return true;
                },
                isLast: true).GetAwaiter().GetResult();
        }
        finally
        {
            End();
        }
    }

    private void End()
    {
        _threads.Close();
        _watch.Dispose();
    }

    private Task<T> BeginAsync<T>(Func<T> work, WatchedScene? scene = null, bool hasTurn = false, bool isLast = false)
    {
        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = new CardCall(scene, hasTurn, Fail);
        lock (_gate)
        {
            if (_drained is not null && !isLast)
            {
                if (hasTurn)
                {
                    _turns.Release();
                }

                return Task.FromException<T>(new RayTracerException("The graphics card is being closed."));
            }

            _calls.Add(call);
            _running = _calls.Count;
            scene?.Enter();
            if (_running == 1)
            {
                _watch.Change(_interval, _interval);
            }
        }

        _threads.Run(() =>
        {
            T result;
            try
            {
                result = call.Do(work);
            }
            catch (Exception exception)
            {
                string place = call.ToString();
                if (call.TryEnd())
                {
                    // The wait for the card's answer has a limit of its own.
                    if (Failure == CardFailure.Silent)
                    {
                        _hang ??= place;
                    }

                    Leave(call);
                    Fail(exception);
                }

                return;
            }

            if (call.TryEnd())
            {
                Leave(call);
                answer.SetResult(result);
            }
        });
        return answer.Task;

        void Fail(Exception exception)
        {
            // Read once, because there may be nobody left who does.
            answer.SetException(exception);
            _ = answer.Task.Exception;
        }
    }

    // Called by the one that has ended the call, which is its thread or the watch.
    private void Leave(CardCall call)
    {
        bool isQuiet;
        lock (_gate)
        {
            _calls.Remove(call);
            _running = _calls.Count;
            call.Scene?.Leave();
            isQuiet = _running == 0;
            if (isQuiet)
            {
                _watch.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _drained?.TrySetResult();
            }
        }

        if (call.HasTurn)
        {
            _turns.Release();
        }

        if (isQuiet)
        {
            WhenQuiet();
        }
    }

    private void Look()
    {
        CardCall[] late;
        lock (_gate)
        {
            late = [.. _calls.Where(call => call.TryGiveUp(_limit))];
            if (late.Length > 0)
            {
                _hang ??= string.Join("; ", _calls.OrderByDescending(call => call.Silence));
            }
        }

        // The card first, before anybody learns of it, so that nobody uses it again.
        foreach (CardCall call in late)
        {
            _card ??= call.Starting;
            _card?.GiveUp();
            _isGivenUp = true;
        }

        foreach (CardCall call in late)
        {
            Leave(call);
            call.Tell();
        }
    }
}

/// <summary>A scene on a <see cref="WatchedCard"/>. The counts belong to the card's lock.</summary>
internal sealed class WatchedScene(ICardScene inner)
{
    private int _running;
    private TaskCompletionSource? _unused;

    public ICardScene Inner => inner;

    /// <summary>See <see cref="ICardScene.Bytes"/>.</summary>
    public long Bytes => inner.Bytes;

    public void Enter() => _running++;

    public void Leave()
    {
        if (--_running == 0)
        {
            _unused?.SetResult();
        }
    }

    /// <summary>Ends with the last batch. No new one may begin after this has been called.</summary>
    public Task Unused()
    {
        if (_running == 0)
        {
            return Task.CompletedTask;
        }

        _unused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return _unused.Task;
    }
}
