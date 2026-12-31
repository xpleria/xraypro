using System.Diagnostics;
using System.Runtime.CompilerServices;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>What becomes of a piece of work that has not begun when the card fails.</summary>
internal enum CardWork
{
    /// <summary>It ends with the same error.</summary>
    Use,

    /// <summary>It is still done for a lost card, but not for one that does not answer.</summary>
    Release,

    /// <summary>It is always done.</summary>
    Close,
}

/// <summary>
/// A piece of work on a card, done by one thread. It notes each call of the driver before it is made, so that one that never
/// comes back can be noticed and named.
/// </summary>
/// <remarks>
/// It either begins or is cancelled before, never both. Once begun it ends once: either its thread ends it, or whoever
/// watches gives it up. After that the thread gets into no further call of the driver, and what it still brings is dropped.
/// </remarks>
/// <param name="scene">The scene that it needs, if any.</param>
/// <param name="hasTurn">Whether it has one of the turns for batches.</param>
/// <param name="fail">Tells whoever waits that no answer will come.</param>
/// <param name="kind">What becomes of it when the card fails.</param>
internal sealed class CardCall(WatchedScene? scene, bool hasTurn, Action<Exception> fail, CardWork kind = CardWork.Use)
{
    private const long GivenUp = -1;
    private const long Ended = -2;
    private const long Waiting = -3;
    private const long Cancelled = -4;

    [ThreadStatic]
    private static CardCall? _current;

    // When the last call of the driver began, or one of the values above. Every change is a comparison and an exchange in
    // one step, so that the thread and the watch can never both go on.
    private long _since = Waiting;
    private volatile string _where = "waiting for a thread";
    private volatile int _line;
    private volatile ICard? _starting;
    private TimeSpan _waited;

    public WatchedScene? Scene => scene;

    public bool HasTurn => hasTurn;

    public CardWork Kind => kind;

    /// <summary>What the threads are given for it. Set before anybody else knows the call.</summary>
    public CardThreads.Work? Work { get; set; }

    /// <summary>Whether no thread has taken it yet. The time does not count until then.</summary>
    public bool IsWaiting => Volatile.Read(ref _since) == Waiting;

    /// <summary>The card that this call is starting, known before its first call of the driver.</summary>
    public ICard? Starting => _starting;

    /// <summary>Time since the last call of the driver began; 0 before the first. After giving up it stands still.</summary>
    public TimeSpan Silence => Volatile.Read(ref _since) is var since and >= 0 ? Stopwatch.GetElapsedTime(since) : _waited;

    /// <summary>Notes that the calling thread is about to call the driver, or to wait for something else that may hang.</summary>
    /// <exception cref="RayTracerException">The work has been given up.</exception>
    public static void Note([CallerMemberName] string where = "", [CallerLineNumber] int line = 0)
    {
        if (_current is { } call)
        {
            call.Go(Stopwatch.GetTimestamp());

            // After the exchange, so that a thread that comes back too late does not cover up where it was.
            (call._where, call._line) = (where, line);
        }
    }

    /// <summary>Notes the card that the calling thread is starting.</summary>
    public static void NoteStart(ICard card)
    {
        if (_current is { } call)
        {
            call._starting = card;
        }
    }

    /// <summary>What the thread is in, and for how long.</summary>
    public override string ToString() =>
        FormattableString.Invariant($"{_where}, line {_line}, for {Silence.TotalSeconds:F1} s");

    /// <summary>A thread takes the work. From here on the time counts. False if it was cancelled before.</summary>
    public bool TryBegin()
    {
        if (Interlocked.CompareExchange(ref _since, Stopwatch.GetTimestamp(), Waiting) != Waiting)
        {
            return false;
        }

        _where = "beginning";
        return true;
    }

    /// <summary>Does the work after <see cref="TryBegin"/>, unless it has been given up already.</summary>
    public T Do<T>(Func<T> work)
    {
        _current = this;
        try
        {
            Note("beginning", 0);
            return work();
        }
        finally
        {
            _current = null;
        }
    }

    /// <summary>Called by the thread when it has finished. False if the work has been given up.</summary>
    public bool TryEnd()
    {
        try
        {
            Go(Ended);
            return true;
        }
        catch (RayTracerException)
        {
            return false;
        }
    }

    /// <summary>Cancels the work if no thread has taken it yet. If this is true, it never begins.</summary>
    public bool TryCancel() => Interlocked.CompareExchange(ref _since, Cancelled, Waiting) == Waiting;

    /// <summary>
    /// Gives the work up if its thread has been silent for that long. False if it has not begun, has ended, or is not late.
    /// </summary>
    public bool TryGiveUp(TimeSpan limit)
    {
        long since = Volatile.Read(ref _since);
        if (since < 0)
        {
            return false;
        }

        _waited = Stopwatch.GetElapsedTime(since);
        return _waited >= limit && Interlocked.CompareExchange(ref _since, GivenUp, since) == since;
    }

    /// <summary>Tells whoever waits why no answer will come.</summary>
    public void Fail(Exception exception) => fail(exception);

    /// <summary>Tells whoever waits, after <see cref="TryGiveUp"/>.</summary>
    public void Tell() => fail(new RayTracerException(
        CardFailure.Silent.Message(), new TimeoutException($"The driver has not come back from {this}.")));

    private void Go(long next)
    {
        // Only the thread itself writes times, so a difference means that the work has been given up.
        long since = Volatile.Read(ref _since);
        if (since < 0 || Interlocked.CompareExchange(ref _since, next, since) != since)
        {
            throw new RayTracerException(CardFailure.Silent.Message());
        }
    }
}
