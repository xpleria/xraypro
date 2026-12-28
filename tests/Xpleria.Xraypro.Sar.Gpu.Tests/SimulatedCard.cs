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

    public string Name => "simulated";

    public CardFailure Failure { get; private set; }

    /// <summary>Called while a scene is being sent.</summary>
    public Action<CancellationToken> WhenSending { get; set; } = _ => { };

    /// <summary>Called while a batch is on the way.</summary>
    public Action WhenTracing { get; set; } = () => { };

    public List<string> Faults { get; } = [];

    public List<int> Batches { get; } = [];

    public int MostBatchesAtOnce { get; private set; }

    public int LiveScenes { get; private set; }

    public bool IsDisposed { get; private set; }

    /// <summary>Lets the running call fail, and every one after it.</summary>
    public void Fail(CardFailure failure)
    {
        Failure = failure;
        throw new RayTracerException(failure.Message());
    }

    public ICardScene Send(CardGeometry geometry, CancellationToken ct)
    {
        Enter(ref _sending, 1, "scenes sent");
        try
        {
            Failure.ThrowIfFailed();
            WhenSending(ct);
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                LiveScenes++;
            }

            return new Scene(this, _processor.PrepareAsync(geometry.Source, CancellationToken.None).AsTask().GetAwaiter().GetResult());
        }
        finally
        {
            Interlocked.Decrement(ref _sending);
        }
    }

    public void Trace(ICardScene scene, ReadOnlySpan<Ray> rays, Span<RayHit> hits, bool any)
    {
        int now = Enter(ref _tracing, int.MaxValue, "batches");
        var used = (Scene)scene;
        used.Enter();
        lock (_gate)
        {
            Batches.Add(rays.Length);
            MostBatchesAtOnce = Math.Max(MostBatchesAtOnce, now);
        }

        try
        {
            Failure.ThrowIfFailed();
            WhenTracing();
            var answer = new RayHit[rays.Length];
            used.Inner.TraceAsync(rays.ToArray(), answer, any ? RayQuery.AnyHit : RayQuery.Nearest, CancellationToken.None)
                .AsTask().GetAwaiter().GetResult();
            answer.CopyTo(hits);
        }
        finally
        {
            used.Leave();
            Interlocked.Decrement(ref _tracing);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            Note(IsDisposed, "card released twice");

            // Of a card that does not answer nothing is released, so there the order does not matter.
            Note(LiveScenes > 0 && Failure != CardFailure.Silent, "card released before its scenes");
            IsDisposed = true;
        }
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

    private sealed class Scene(SimulatedCard card, IRayScene inner) : ICardScene
    {
        private int _running;
        private bool _released;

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
            }
        }
    }
}
