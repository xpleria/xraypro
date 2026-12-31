using Silk.NET.Vulkan;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu;

/// <summary>
/// Traces rays on a graphics card through Vulkan. Make one when the application starts, use it for all imagers, and
/// dispose it after them.
/// </summary>
/// <remarks>
/// After the card was lost, the next image starts it again. If it is lost twice without a finished image between, or has
/// not answered twice in all, it is not used again; <see cref="UnavailableReason"/> then says so.
/// </remarks>
public sealed class VulkanRayTracer : IRayTracer, IAsyncDisposable, IDisposable
{
    // After so many failures of one kind the card is left alone. What belongs to a card that does not answer is never
    // released, so this also limits what can be lost that way.
    private const int MostFailures = 2;

    private readonly ProcessorRayTracer _processor = new();
    private readonly CardSettings _settings;
    private readonly Func<CardSettings, ICard> _start;

    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The card for new scenes; null before the next attempt. Cards that failed live on until their scenes are released.
    private CardInUse? _current;
    private int _cards;

    // The start of a new card, if there is one.
    private NewStart? _starting;

    // Ends when no call uses the last card that failed any more; null if none has failed.
    private Ending? _quiet;

    // One that has ended, but nobody has been told yet, because that must not happen inside the lock.
    private Ending? _untold;

    // Cards that failed and still hold memory. Replaced as a whole, because accounts read it without the tracer's lock.
    private volatile WatchedCard[] _failed = [];

    // Losses since the last finished image, and cards that did not answer or not completely, with how the last one failed.
    private int _losses;
    private int _silences;
    private CardFailure _silence = CardFailure.Silent;

    // Set once no scene can be prepared any more.
    private string? _reason;
    private string? _deviceName;
    private bool _disposed;

    /// <summary>
    /// Starts the card, which takes a moment. Without a suitable card this does not throw; <see cref="UnavailableReason"/>
    /// then says why, and preparing a scene fails.
    /// </summary>
    /// <param name="options">Settings; null means the defaults.</param>
    /// <exception cref="InvalidRequestException">An option is out of range.</exception>
    public VulkanRayTracer(VulkanRayTracerOptions? options = null)
        : this(
            new CardSettings { MaxMemoryBytes = Checked(options?.MaxCardMemoryBytes) },
            settings => new VulkanCard(Vk.GetApi, options?.DeviceName, settings))
    {
    }

    internal VulkanRayTracer(CardSettings settings, Func<CardSettings, ICard> start)
    {
        (_settings, _start) = (settings, start);
        try
        {
            Use(new WatchedCard(settings, start));
        }
        catch (RayTracerException exception) when (exception.InnerException is NoThreadException)
        {
            // That says nothing about the card. The first image tries again.
        }
        catch (RayTracerException exception)
        {
            _reason = exception.Message;
        }
    }

    /// <inheritdoc/>
    public string Name => "vulkan/1";

    /// <summary>
    /// The card and its driver, for the application's log; null if there is no suitable card, or if it has not answered yet.
    /// </summary>
    public string? DeviceName
    {
        get
        {
            lock (_gate)
            {
                return _deviceName;
            }
        }
    }

    /// <summary>Why the card is not used any more; null while it is, also if it is about to be started again.</summary>
    public string? UnavailableReason
    {
        get
        {
            lock (_gate)
            {
                return _reason;
            }
        }
    }

    /// <summary>Memory reserved on the present card.</summary>
    internal long HeldBytes
    {
        get
        {
            lock (_gate)
            {
                return _current?.Account.Held ?? 0;
            }
        }
    }

    /// <summary>What failed cards still hold.</summary>
    internal long FailedBytes => _failed.Sum(card => card.TakenBytes);

    /// <summary>For each card whose driver did not come back: what its threads were in.</summary>
    internal IReadOnlyList<string> Hangs => [.. _failed.Select(card => card.Hang).OfType<string>()];

    /// <inheritdoc/>
    /// <exception cref="ObjectDisposedException">The tracer has been disposed.</exception>
    public async ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ct.ThrowIfCancellationRequested();
        CardInUse card = await EnterAsync(ct).ConfigureAwait(false);
        try
        {
            return await PrepareAsync(card, geometry, ct).ConfigureAwait(false);
        }
        finally
        {
            EndCall(card);
        }
    }

    /// <summary>
    /// Refuses new scenes, waits until those in use are released, and releases the card. A second call waits for the same
    /// end.
    /// </summary>
    /// <remarks>
    /// Not the inner task itself: whoever awaits that with a context of its own, such as a user interface, would have the
    /// context called by the thread that ends the card, inside our lock.
    /// </remarks>
    public async ValueTask DisposeAsync() => await End().ConfigureAwait(false);

    /// <summary>The same as <see cref="DisposeAsync"/>; the calling thread waits.</summary>
    public void Dispose()
    {
        // Directly, so that this needs no thread of the pool: the caller may hold the last one.
        End().GetAwaiter().GetResult();
    }

    private Task End()
    {
        NewStart? unused = null;
        lock (_gate)
        {
            _disposed = true;
            _reason ??= "The tracer has been disposed.";
            if (_current is not null)
            {
                Settle(_current);
            }

            // One that has not begun may be waiting for a thread of the pool, and the caller may hold the last one.
            if (_starting is { } start && start.TryTake())
            {
                _starting = null;
                unused = start;
            }

            EndIfUnused();
        }

        // Those who wait look again, and find the tracer disposed.
        unused?.Ending.Note();
        unused?.Ending.Tell();
        TellQuiet();
        return _ended.Task;
    }

    private static long? Checked(long? bytes) => bytes is null or > 0
        ? bytes
        : throw new InvalidRequestException(nameof(VulkanRayTracerOptions.MaxCardMemoryBytes), "at least 1 is expected.");

    // Counts a new scene and a call on the present card. After a failure the first one to come starts the card again, but
    // only when all calls on the old one have ended: until then a card that was reported as lost may turn out not to answer.
    // Those calls end within the time limit, or when the processor has finished a tree that it is building.
    private async Task<CardInUse> EnterAsync(CancellationToken ct)
    {
        while (true)
        {
            Ending next;
            NewStart? mine = null;
            try
            {
                lock (_gate)
                {
                    // Also after a wait: an image that was cancelled at the last moment must not start a card.
                    ct.ThrowIfCancellationRequested();
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    if (_current is not null)
                    {
                        Settle(_current);
                    }

                    if (_reason is not null)
                    {
                        throw new RayTracerException(_reason);
                    }

                    if (_current is { } card)
                    {
                        card.Scenes++;
                        card.Calls++;
                        return card;
                    }

                    next = _quiet is { HasEnded: false } ? _quiet : (_starting ??= mine = new NewStart(_settings)).Ending;
                }
            }
            finally
            {
                // Outside the lock: the pool may have to start a thread for each of the two, and that holds up whoever asks.
                // The start first, because all images wait for it.
                if (mine is not null)
                {
                    HandOver(mine);
                }

                TellQuiet();
            }

            await next.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    // A slow start must not hold a thread of the pool, where the application would miss it. So the pool only starts the thread
    // that does it: that takes a moment too, in which the image could not be cancelled. Without the context of the image,
    // because entering that can call the application.
    private void HandOver(NewStart start)
    {
        try
        {
            ThreadPool.UnsafeQueueUserWorkItem(
                _ =>
                {
                    try
                    {
                        CardThreads.StartOwn(() => StartAgain(start), "Xraypro graphics card start", _settings.StartThread);
                    }
                    catch (RayTracerException exception)
                    {
                        Refuse(start, exception);
                    }
                },
                null);
        }
        catch (Exception exception)
        {
            // The pool got no thread for it. The work may be in its queue all the same, and then comes too late.
            Refuse(start, NoThreadException.Report(exception));
        }
    }

    private void Refuse(NewStart start, RayTracerException failure)
    {
        if (start.TryTake())
        {
            EndStart(start, null, null, failure);
        }
    }

    // A card that does not start again counts like one that is lost at once, so this ends after a few attempts. If only a
    // thread was missing, nothing is counted, and the images that wait are told.
    private void StartAgain(NewStart start)
    {
        if (!start.TryTake())
        {
            return;
        }

        WatchedCard? card = null;
        string? reason = null;
        Exception? failure = null;
        try
        {
            card = new WatchedCard(_settings, _start);
        }
        catch (RayTracerException exception) when (exception.InnerException is NoThreadException)
        {
            failure = exception;
        }
        catch (RayTracerException exception)
        {
            // The images try again, and read the reason if this was the last attempt.
            reason = exception.Message;
        }
        catch (Exception exception)
        {
            // On a thread of our own nobody else would catch it, and the process would end.
            (reason, failure) = ("The start failed unexpectedly.", exception);
        }

        EndStart(start, card, reason, failure);
    }

    // Called only by the one who has taken the start. Whoever waits is told after everybody else can see the result. A reason
    // is given if the attempt counts, a failure if the images must be told.
    private void EndStart(NewStart start, WatchedCard? card, string? reason, Exception? failure)
    {
        bool hasOwner = false;
        try
        {
            lock (_gate)
            {
                CardInUse? use = card is null ? null : Use(card);
                hasOwner = true;
                _starting = null;
                if (use is not null)
                {
                    Settle(use);
                }
                else if (reason is not null)
                {
                    _losses++;
                    StopIfHopeless(reason);
                }

                EndIfUnused();
            }
        }
        catch (Exception exception)
        {
            // Without memory even this can fail. The images must be told, and the process must not end.
            failure ??= exception;
            if (!hasOwner)
            {
                GiveUp(start, card!);
            }
        }

        start.Ending.Note(failure);
        start.Ending.Tell();
        TellQuiet();
    }

    // The start stays the present one until its card is closed, so that disposing the tracer waits for that.
    private void GiveUp(NewStart start, WatchedCard card)
    {
        try
        {
            CloseUnowned(start, card);
        }
        catch (Exception)
        {
            Forget(start);
        }
    }

    // Apart from its caller, because the callback needs memory as soon as this begins, and the caller must catch that.
    private void CloseUnowned(NewStart start, WatchedCard card) => card.Close(_ => Forget(start));

    private void Forget(NewStart start)
    {
        lock (_gate)
        {
            if (_starting == start)
            {
                _starting = null;
                EndIfUnused();
            }
        }
    }

    /// <summary>
    /// The start of a new card. It is taken once: by the thread that does it, by whoever finds that there is no thread, or by
    /// the end of the tracer. Who comes later does nothing.
    /// </summary>
    private sealed class NewStart(CardSettings settings)
    {
        private int _isTaken;

        /// <summary>Ends when the images may look again, or with what they are told.</summary>
        public Ending Ending { get; } = new(settings);

        public bool TryTake() => Interlocked.Exchange(ref _isTaken, 1) == 0;
    }

    private CardInUse Use(WatchedCard card)
    {
        var use = new CardInUse(card, _settings, () => _failed.Sum(old => old.TakenBytes));
        card.WhenQuiet = () =>
        {
            lock (_gate)
            {
                Settle(use);
            }

            TellQuiet();
        };
        _current = use;
        _cards++;
        _deviceName = card.Name ?? _deviceName;
        return use;
    }

    private void Finish(CardInUse card)
    {
        lock (_gate)
        {
            if (card == _current && card.Card.Failure == CardFailure.None)
            {
                _losses = 0;
            }
        }
    }

    private void Leave(CardInUse card)
    {
        lock (_gate)
        {
            card.Scenes--;
            Settle(card);
        }

        TellQuiet();
    }

    private bool StartCall(CardInUse card)
    {
        lock (_gate)
        {
            if (card.Card.Failure != CardFailure.None)
            {
                return false;
            }

            card.Calls++;
            return true;
        }
    }

    private void EndCall(CardInUse card)
    {
        lock (_gate)
        {
            card.Calls--;
            Settle(card);
        }

        TellQuiet();
    }

    // Called after the lock wherever Settle may have been called inside it.
    private void TellQuiet() => Interlocked.Exchange(ref _untold, null)?.Tell();

    // Called inside the lock, like all below, whenever a card or its use may have changed: counts a failure once, however
    // many images notice it, and releases a card that is needed no more. TellQuiet must follow after the lock.
    private void Settle(CardInUse card)
    {
        // Read before the failure: whoever gives a card up notes that first and then ends the call.
        bool isQuiet = card.Calls == 0 && card.Card.Running == 0;
        CardFailure failure = card.Card.Failure;
        if (failure != CardFailure.None && !card.HasFailed)
        {
            card.HasFailed = true;
            _failed = [.. _failed, card.Card];
            _quiet = card.Quiet;
            if (card == _current)
            {
                _current = null;
            }
        }

        // A card that was reported as lost may turn out not to answer either, as long as a call is running. So the failure is
        // counted, and the end of all attempts decided, only after the last call. The card may still work for calls that were
        // cancelled.
        if (card.HasFailed && isQuiet)
        {
            if (!card.Quiet.HasEnded)
            {
                _losses += failure == CardFailure.Lost ? 1 : 0;
                card.Quiet.Note();
                _untold = card.Quiet;
            }

            // A lost card may still hang when it is closed, or when a scene is released after its last call. It then counts
            // as both, each once.
            if (failure.MayStillWork() && !card.IsCountedAsSilent)
            {
                card.IsCountedAsSilent = true;
                _silence = failure;
                _silences++;
            }

            // A card without a name has never got through its start.
            StopIfHopeless(card.Card.Name is null
                ? "The driver did not answer during the start, or did not release everything after it."
                : null);
        }

        // Of a card that may still work nothing is released, so nobody has to wait for its scenes either, only for calls
        // that may still use the caller's memory.
        bool isUnused = isQuiet && (card.Scenes == 0 || failure.MayStillWork());
        if (isUnused && !card.IsReleased && (_reason is not null || card != _current))
        {
            card.IsReleased = true;
            if (card == _current)
            {
                _current = null;
            }

            // Only hands the work over. The card's own threads do it: the application may keep those of the pool busy.
            card.Card.Close(failure => NoteClosed(card.Card, isClosed: failure is null));
        }
    }

    // Called by a thread of the card or by its watch; at the end of Settle, inside the lock, if there was nothing to do.
    private void NoteClosed(WatchedCard card, bool isClosed)
    {
        lock (_gate)
        {
            // What was not released still counts against the limit of the next card.
            if (isClosed && !card.Failure.MayStillWork())
            {
                _failed = [.. _failed.Where(old => old != card)];
            }

            _cards--;
            EndIfUnused();
        }
    }

    // If the last attempt did not get through its start, the user must read that, and not only that a card failed before. The
    // first start may have been too slow only; then there was never a card that could fail.
    private void StopIfHopeless(string? start)
    {
        if (_silences >= MostFailures || _losses >= MostFailures)
        {
            CardFailure failure = _silences >= MostFailures ? _silence : CardFailure.Lost;
            _reason ??= start is null
                ? failure.Message() + " It has failed before and is not used again."
                : (_deviceName is null
                    ? "No suitable graphics card was found, and none is looked for again."
                    : "The graphics card has failed, did not start again and is not used again.") + " Reason: " + start;
        }
    }

    // Nobody sees the end of the tracer before every card is released.
    private void EndIfUnused()
    {
        if (_disposed && _cards == 0 && _starting is null)
        {
            _ended.TrySetResult();
        }
    }

    // The memory of the card is reserved first, so that a scene without room costs almost nothing. Then the scene is sent
    // while the processor builds its own tree. If one of the two fails, the other is stopped.
    private async ValueTask<IRayScene> PrepareAsync(CardInUse use, RayGeometry geometry, CancellationToken ct)
    {
        WatchedCard card = use.Card;
        CardAccount.Reservation? place = null;
        Task<WatchedScene>? sending = null;
        IRayScene? own = null;

        // Sending uses it too, so it is released only when that has ended: below, or in UndoAsync.
        var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            CardGeometry parts = await Task.Run(() => new CardGeometry(geometry), ct).ConfigureAwait(false);
            if (!parts.IsEmpty)
            {
                CardNeed need = await card.MeasureAsync(parts, ct).WaitAsync(ct).ConfigureAwait(false);
                place = await use.Account.ReserveAsync(need, ct).ConfigureAwait(false);
                sending = SendAsync(card, parts, place, stop);
            }

            try
            {
                own = await _processor.PrepareAsync(parts.Source, stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (sending is not null && !ct.IsCancellationRequested)
            {
                // Stopped because sending failed, so that failure is the one to report.
                await sending.WaitAsync(ct).ConfigureAwait(false);
                throw;
            }

            WatchedScene? sent = sending is null ? null : await sending.WaitAsync(ct).ConfigureAwait(false);

            // The card may have failed while the processor was still building its tree.
            card.Failure.ThrowIfFailed();
            var scene = new VulkanRayScene(
                card, sent, own, _settings, () => StartCall(use), () => EndCall(use), () => Finish(use),
                () =>
                {
                    place?.Dispose();
                    Leave(use);
                });

            // Last, because whatever fails before still needs it.
            stop.Dispose();
            return scene;
        }
        catch
        {
            await Task.WhenAny(
                UndoAsync(use, sending, place, own, stop), Task.Delay(_settings.Courtesy, CancellationToken.None)).ConfigureAwait(false);
            throw;
        }
    }

    // Counts the scene and its memory until the card has really let go of them, also when nobody waits for that any more.
    // Whatever fails on the way, the next step is still taken: otherwise the end of the tracer would wait for ever.
    private async Task UndoAsync(
        CardInUse use, Task<WatchedScene>? sending, CardAccount.Reservation? place, IRayScene? own, CancellationTokenSource stop)
    {
        try
        {
            await stop.CancelAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (own is not null)
            {
                await own.DisposeAsync().AsTask().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            if (sending is not null)
            {
                await ((Task)sending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (sending.IsCompletedSuccessfully)
                {
                    await use.Card.ReleaseAsync(await sending.ConfigureAwait(false)).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            stop.Dispose();
            place?.Dispose();
            Leave(use);
        }
    }

    private static async Task<WatchedScene> SendAsync(
        WatchedCard card, CardGeometry parts, CardAccount.Reservation place, CancellationTokenSource stop)
    {
        try
        {
            WatchedScene sent = await card.SendAsync(parts, stop.Token).ConfigureAwait(false);
            place.Keep(sent.Bytes);
            return sent;
        }
        catch
        {
            await stop.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>A started card and who uses it. The counts belong to the tracer's lock.</summary>
    private sealed class CardInUse(WatchedCard card, CardSettings settings, Func<long> earlier)
    {
        public WatchedCard Card => card;

        public CardAccount Account { get; } = new(card, settings, earlier);

        public int Scenes { get; set; }

        /// <summary>Calls of the tracer and of scenes on this card that are running.</summary>
        public int Calls { get; set; }

        /// <summary>Set when the card has failed and no call uses it any more, so that its failure is final.</summary>
        public Ending Quiet { get; } = new(settings);

        /// <summary>Whether the tracer has noticed that the card failed.</summary>
        public bool HasFailed { get; set; }

        public bool IsCountedAsSilent { get; set; }

        public bool IsReleased { get; set; }
    }
}
