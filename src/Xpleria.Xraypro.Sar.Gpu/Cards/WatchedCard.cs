using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>
/// A card whose driver may hang in any call. All work on it is done by threads of its own, and whoever waits for them does
/// so for a limited time: a thread that has made no new call of the driver for <see cref="CardSettings.TimeLimit"/> is given
/// up, and the card with it. Nothing of such a card is used or released again, except by the thread that hangs, if its call
/// comes back after all.
/// </summary>
/// <remarks>
/// Waiting can be cancelled. Work that no thread has taken yet is then never begun. Other work goes on without anybody
/// waiting, but still counts in <see cref="Running"/> and is still given up after the time limit.
/// </remarks>
internal sealed class WatchedCard
{
    private readonly CardThreads _threads;
    private readonly SemaphoreSlim _turns;
    private readonly TimeSpan _limit;
    private readonly TimeSpan _interval;
    private readonly ManualResetEventSlim _hasEnded = new();

    private readonly Lock _gate = new();
    private readonly List<CardCall> _calls = [];
    private volatile int _running;
    private volatile bool _isGivenUp;
    private volatile ICard? _card;
    private volatile string? _hang;

    // Set when the card is being closed. From then on it takes no more work.
    private bool _isClosing;

    // Called once when nothing runs any more, if the card is being closed.
    private Action? _whenDrained;
    private volatile bool _isWatched;

    /// <summary>
    /// Starts the card. If the driver hangs, this returns after the time limit with a card that has failed. It also returns
    /// one if the start fails and not everything can be released, because what is left counts against the next card.
    /// </summary>
    /// <exception cref="RayTracerException">
    /// There is no suitable card, or it does not start. With <see cref="NoThreadException"/> as its cause it says nothing
    /// about the card.
    /// </exception>
    public WatchedCard(CardSettings settings, Func<CardSettings, ICard> start)
    {
        _turns = new SemaphoreSlim(settings.BatchesAtOnce);
        _limit = settings.TimeLimit;
        _interval = TimeSpan.FromMilliseconds(Math.Clamp(_limit.TotalMilliseconds / 20, 10, 500));

        _threads = new CardThreads(settings.StartThread);
        try
        {
            // Not a timer: that needs a thread of the pool, and the application may keep all of them busy.
            CardThreads.StartOwn(Watch, "Xraypro graphics card watch");
            ICard card = BeginAsync(() => start(settings)).GetAwaiter().GetResult();
            (_card, Name, OwnBytes) = (card, card.Name, card.OwnBytes);
        }
        catch (Exception)
        {
            // One that was given up is closed like any other, and until then the watch goes on.
            if (!_isGivenUp)
            {
                End();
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

    public CardFailure Failure
    {
        get
        {
            // A card whose answer was incomplete may be given up as well. The first reason stays. The order matters: whoever
            // sees that the card was given up then also sees the reason that the card itself noted before.
            bool isGivenUp = _isGivenUp;
            CardFailure failure = _card?.Failure ?? CardFailure.None;
            return isGivenUp && !failure.MayStillWork() ? CardFailure.Silent : failure;
        }
    }

    /// <summary>What every thread was in when the card was given up, longest first; null if that has not happened.</summary>
    public string? Hang => _hang;

    /// <summary>Pieces of work that have not ended, also those that nobody waits for any more.</summary>
    public int Running => _running;

    /// <summary>Threads of this card that have not ended.</summary>
    public int Threads => _threads.Living + (_isWatched ? 1 : 0);

    /// <summary>Work that no thread has taken yet.</summary>
    public int Queued => _threads.Queued;

    /// <summary>Called on any thread whenever <see cref="Running"/> has become 0.</summary>
    public Action WhenQuiet { get; set; } = () => { };

    /// <summary>See <see cref="ICard.ReadLimit"/>.</summary>
    public Task<long> ReadLimitAsync(long earlier) => BeginAsync(() => _card!.ReadLimit(earlier));

    /// <summary>See <see cref="ICard.Measure"/>.</summary>
    public Task<CardNeed> MeasureAsync(CardGeometry geometry, CancellationToken ct) =>
        BeginAsync(() => _card!.Measure(geometry), ct);

    /// <summary>See <see cref="ICard.Send"/>. Whoever does not wait for the end must still release the scene.</summary>
    public Task<WatchedScene> SendAsync(CardGeometry geometry, CancellationToken ct) =>
        BeginAsync(() => new WatchedScene(_card!.Send(geometry, ct)), ct);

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
        try
        {
            Task answer = BeginAsync(
                () =>
                {
                    _card!.Trace(scene.Inner, batch, any);
                    return true;
                },
                ct, scene, hasTurn: true);
            await answer.WaitAsync(ct).ConfigureAwait(false);

            // What a card answers around the moment in which it fails is worth nothing.
            Failure.ThrowIfFailed();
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
        if (Failure.MayStillWork())
        {
            return;
        }

        try
        {
            await BeginAsync(
                () =>
                {
                    scene.Inner.Dispose();
                    return true;
                },
                kind: CardWork.Release).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Nobody who waits here can do anything about it. If the driver hung, the card has failed, and what it holds is
            // counted there.
        }
    }

    /// <summary>
    /// Takes no more work and closes the card once nothing runs any more. This does not wait. Of a card that does not answer
    /// nothing is released, so that needs no thread. To be called once.
    /// </summary>
    /// <param name="closed">Called once at the end, with the failure or null; before this returns if there is nothing to do.</param>
    public void Close(Action<Exception?> closed)
    {
        lock (_gate)
        {
            _isClosing = true;
            if (_running > 0)
            {
                // What has begun ends within the limit or is given up.
                _whenDrained = CloseCard;
                return;
            }
        }

        CloseCard();

        void CloseCard()
        {
            if (Failure.MayStillWork())
            {
                EndWith(null);
                return;
            }

            Begin(
                () =>
                {
                    _card?.Dispose();
                    return true;
                },
                _ => EndWith(null), EndWith, kind: CardWork.Close);
        }

        void EndWith(Exception? failure)
        {
            End();
            closed(failure);
        }
    }

    private void End()
    {
        _threads.Close();
        _hasEnded.Set();
    }

    private Task<T> BeginAsync<T>(
        Func<T> work, CancellationToken ct = default, WatchedScene? scene = null, bool hasTurn = false, CardWork kind = CardWork.Use)
    {
        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Begin(
            () =>
            {
                // A thread may take the work just before LetCancel is told.
                ct.ThrowIfCancellationRequested();
                return work();
            },
            answer.SetResult, Fail, scene, hasTurn, kind, LetCancel);
        return answer.Task;

        // Before a thread can take the work: whoever has cancelled must be able to rely on it.
        void LetCancel(CardCall call)
        {
            if (!ct.CanBeCanceled)
            {
                return;
            }

            CancellationTokenRegistration registration = ct.UnsafeRegister(
                _ =>
                {
                    if (TryCancel(call))
                    {
                        Leave(call);
                        call.Fail(new OperationCanceledException(ct));
                    }
                },
                null);
            _ = answer.Task.ContinueWith(
                _ => registration.Unregister(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        void Fail(Exception exception)
        {
            // Read once, because there may be nobody left who does.
            answer.SetException(exception);
            _ = answer.Task.Exception;
        }
    }

    // Hands work to a thread. Either done or fail is called once, never inside a lock of this class.
    private void Begin<T>(
        Func<T> work, Action<T> done, Action<Exception> fail, WatchedScene? scene = null, bool hasTurn = false,
        CardWork kind = CardWork.Use, Action<CardCall>? letCancel = null)
    {
        var call = new CardCall(scene, hasTurn, fail, kind);

        // Releasing and closing wait for a thread instead of being refused. There is one that comes back: the card still
        // answers, so not all of them hang.
        call.Work = new CardThreads.Work(() => Do(call, work, done), kind == CardWork.Use ? Refuse : null);
        string? refusal;
        lock (_gate)
        {
            // In the lock, so that DropWaiting finds whatever was let in before the card failed.
            refusal = _isClosing && kind != CardWork.Close ? "The graphics card is being closed."
                : IsDropped(kind, Failure) ? Failure.Message()
                : null;
            if (refusal is null)
            {
                _calls.Add(call);
                _running = _calls.Count;
                scene?.Enter();
            }
        }

        if (refusal is not null)
        {
            if (hasTurn)
            {
                _turns.Release();
            }

            fail(new RayTracerException(refusal));
            return;
        }

        letCancel?.Invoke(call);
        if (call.IsWaiting)
        {
            _threads.Run(call.Work);
        }

        void Refuse(Exception cause)
        {
            if (call.TryCancel())
            {
                Leave(call);
                call.Fail(NoThreadException.Report(cause));
            }
        }
    }

    // Whoever cancels a call that is waiting does it here, so that nothing of it stays in the queue.
    private bool TryCancel(CardCall call)
    {
        if (!call.TryCancel())
        {
            return false;
        }

        _threads.Drop(call.Work!);
        return true;
    }

    // On a thread of the card.
    private void Do<T>(CardCall call, Func<T> work, Action<T> done)
    {
        // False if it was cancelled. Whoever did that has told whoever waits.
        if (!call.TryBegin())
        {
            return;
        }

        T result;
        try
        {
            result = call.Do(() =>
            {
                // It may have failed while this was waiting, and not everything asks the card before it calls the driver.
                if (IsDropped(call.Kind, Failure))
                {
                    Failure.ThrowIfFailed();
                }

                return work();
            });
        }
        catch (Exception exception)
        {
            string place = call.ToString();

            // False if it was given up. Somebody else has told whoever waits.
            if (call.TryEnd())
            {
                // The wait for the card's answer has a limit of its own.
                if (Failure == CardFailure.Silent)
                {
                    _hang ??= place;
                }

                // The start failed, and then a release did. Nobody else knows this card.
                if (call.Starting is { Failure: CardFailure.Silent } started)
                {
                    _card ??= started;
                    _hang ??= place;
                    _isGivenUp = true;
                }

                Leave(call);
                DropWaiting();
                call.Fail(exception);
            }

            return;
        }

        if (call.TryEnd())
        {
            Leave(call);
            DropWaiting();
            done(result);
        }
    }

    private static bool IsDropped(CardWork kind, CardFailure failure) => failure switch
    {
        CardFailure.None => false,
        CardFailure.Lost => kind == CardWork.Use,
        _ => kind != CardWork.Close,
    };

    // Ends what has not begun if the card has failed: nobody has to wait for a thread that could do nothing with it.
    private void DropWaiting()
    {
        CardFailure failure = Failure;
        if (failure == CardFailure.None)
        {
            return;
        }

        CardCall[] dropped;
        lock (_gate)
        {
            dropped = [.. _calls.Where(call => IsDropped(call.Kind, failure) && TryCancel(call))];
        }

        foreach (CardCall call in dropped)
        {
            Leave(call);
            call.Fail(new RayTracerException(failure.Message()));
        }
    }

    // Called by the one that has ended the call: its thread, the watch, or whoever cancelled it before it began.
    private void Leave(CardCall call)
    {
        bool isQuiet;
        Action? whenDrained = null;
        lock (_gate)
        {
            _calls.Remove(call);
            _running = _calls.Count;
            call.Scene?.Leave();
            isQuiet = _running == 0;
            if (isQuiet)
            {
                (whenDrained, _whenDrained) = (_whenDrained, null);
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

        whenDrained?.Invoke();
    }

    private void Watch()
    {
        _isWatched = true;
        while (!_hasEnded.Wait(_interval))
        {
            Look();
        }

        _isWatched = false;
    }

    private void Look()
    {
        CardCall[] late;
        lock (_gate)
        {
            late = [.. _calls.Where(call => call.TryGiveUp(_limit))];
            if (late.Length > 0)
            {
                _hang ??= string.Join("; ", _calls.Where(call => !call.IsWaiting).OrderByDescending(call => call.Silence));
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

        if (late.Length > 0)
        {
            DropWaiting();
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
