using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>
/// A card for the tests of the tracer above it. The processor answers its batches. It notes every use that the real one
/// would not survive.
/// </summary>
internal sealed class SimulatedCard : ICard
{
    private readonly ProcessorRayTracer _processor = new();
    private readonly Lock _gate = new();
    private int _sending;
    private int _tracing;
    private long _taken;
    private long _limit = long.MaxValue;

    public string Name => "simulated";

    public CardFailure Failure { get; private set; }

    /// <summary>Scenes that were there when the card first did not answer.</summary>
    public int ScenesAtFailure { get; private set; }

    /// <summary>Called while a scene is being sent.</summary>
    public Action<CancellationToken> WhenSending { get; set; } = _ => { };

    /// <summary>Called while a batch is on the way.</summary>
    public Action WhenTracing { get; set; } = () => { };

    /// <summary>Called when a batch has its hits, before the card's thread says so.</summary>
    public Action WhenAnswered { get; set; } = () => { };

    /// <summary>What each scene needs while it is built, and what it keeps.</summary>
    public (long Greatest, long Kept) Need { get; set; } = (1000, 400);

    /// <summary>What others leave of the card's memory.</summary>
    public long Limit
    {
        get => Volatile.Read(ref _limit);
        set => Volatile.Write(ref _limit, value);
    }

    public long OwnBytes { get; init; }

    public List<string> Faults { get; } = [];

    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<int> Batches { get; } = [];

    public int MostBatchesAtOnce { get; private set; }

    public int LiveScenes { get; private set; }

    public bool IsDisposed { get; private set; }

    /// <summary>Called when the card is closed, before it is.</summary>
    public Action WhenClosing { get; set; } = () => { };

    /// <summary>Ends when the card is closed, which the tracer does on another thread.</summary>
    public Task Closed => _closed.Task;

    /// <summary>Lets the running call fail, and every one after it.</summary>
    public void Fail(CardFailure failure)
    {
        Set(failure);
        throw new RayTracerException(failure.Message());
    }

    public long TakenBytes
    {
        get
        {
            lock (_gate)
            {
                return _taken + (IsDisposed && Failure != CardFailure.Silent ? 0 : OwnBytes);
            }
        }
    }

    public long ReadLimit(long earlier) => Limit;

    public CardNeed Measure(CardGeometry geometry)
    {
        Failure.ThrowIfFailed();
        return new CardNeed(Need.Greatest);
    }

    public ICardScene Send(CardGeometry geometry, CancellationToken ct)
    {
        Enter(ref _sending, 1, "scenes sent");
        (long greatest, long kept) = Need;
        lock (_gate)
        {
            Note(_taken + greatest + OwnBytes > Limit, "more memory taken than there is");
        }

        try
        {
            Failure.ThrowIfFailed();
            WhenSending(ct);
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                LiveScenes++;
                _taken += kept;
            }

            return new Scene(this, kept, _processor.PrepareAsync(geometry.Source, CancellationToken.None).AsTask().GetAwaiter().GetResult());
        }
        finally
        {
            Interlocked.Decrement(ref _sending);
        }
    }

    public void GiveUp() => Set(CardFailure.Silent);

    private void Set(CardFailure failure)
    {
        lock (_gate)
        {
            if (failure == CardFailure.Silent && Failure != CardFailure.Silent)
            {
                ScenesAtFailure = LiveScenes;
            }

            // Like the real one: a card that does not answer stays that, also if the driver reports a loss later.
            if (Failure != CardFailure.Silent)
            {
                Failure = failure;
            }
        }
    }

    public void Trace(ICardScene scene, RayBatch batch, bool any)
    {
        int now = Enter(ref _tracing, int.MaxValue, "batches");
        var used = (Scene)scene;
        used.Enter();
        lock (_gate)
        {
            Batches.Add(batch.Count);
            MostBatchesAtOnce = Math.Max(MostBatchesAtOnce, now);
        }

        try
        {
            Failure.ThrowIfFailed();
            WhenTracing();
            var rays = new Ray[batch.Count];
            var answer = new RayHit[batch.Count];
            batch.CopyRaysTo(rays);
            used.Inner.TraceAsync(rays, answer, any ? RayQuery.AnyHit : RayQuery.Nearest, CancellationToken.None)
                .AsTask().GetAwaiter().GetResult();

            // Like the real one, which looks again before it copies.
            Failure.ThrowIfFailed();
            batch.CopyHitsFrom(answer);
            WhenAnswered();
        }
        finally
        {
            used.Leave();
            Interlocked.Decrement(ref _tracing);
        }
    }

    public void Dispose()
    {
        WhenClosing();
        lock (_gate)
        {
            Note(IsDisposed, "card released twice");

            // Of a card that does not answer nothing is released, so there the order does not matter.
            Note(LiveScenes > 0 && Failure != CardFailure.Silent, "card released before its scenes");
            IsDisposed = true;
        }

        _closed.TrySetResult();
    }

    private int Enter(ref int count, int most, string what)
    {
        int now = Interlocked.Increment(ref count);
        lock (_gate)
        {
            Note(now > most, $"too many {what} at once");
            Note(IsDisposed && Failure != CardFailure.Silent, $"{what} after the release");
        }

        return now;
    }

    private void Note(bool isFault, string what)
    {
        if (isFault)
        {
            Faults.Add(what);
        }
    }

    private sealed class Scene(SimulatedCard card, long bytes, IRayScene inner) : ICardScene
    {
        private int _running;
        private bool _released;

        public long Bytes => bytes;

        public IRayScene Inner => inner;

        public void Enter()
        {
            lock (card._gate)
            {
                card.Note(_released, "batch on a released scene");
                _running++;
            }
        }

        public void Leave()
        {
            lock (card._gate)
            {
                _running--;
            }
        }

        public void Dispose()
        {
            lock (card._gate)
            {
                card.Note(_released, "scene released twice");
                card.Note(_running > 0, "scene released while a batch was on the way");
                card.Note(card.IsDisposed && card.Failure != CardFailure.Silent, "scene released after the card");
                _released = true;
                card.LiveScenes--;
                card._taken -= card.Failure == CardFailure.Silent ? 0 : bytes;
            }
        }
    }
}
