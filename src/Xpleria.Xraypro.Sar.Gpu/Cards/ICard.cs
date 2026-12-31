using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>
/// A card that has been started. Its methods work on the calling thread and have finished when they return; if the driver
/// hangs, they never do. So only <see cref="WatchedCard"/> calls them, on threads that nobody has to wait for. Whoever uses
/// it sends one scene at a time, into memory that <see cref="CardAccount"/> has reserved, and no more batches at once than
/// the settings say.
/// </summary>
internal interface ICard : IDisposable
{
    /// <summary>The card and its driver.</summary>
    string Name { get; }

    /// <summary>Whether the card has failed. Once it has, it stays so, and every further call throws.</summary>
    CardFailure Failure { get; }

    /// <summary>Memory of the card that it needs for itself, without any scene.</summary>
    long OwnBytes { get; }

    /// <summary>
    /// Memory of the card that is taken now, <see cref="OwnBytes"/> included. After a failure this is what has not been
    /// released yet; of a card that may still work it stays for ever.
    /// </summary>
    long TakenBytes { get; }

    /// <summary>
    /// Reads how much memory of the card this one may use at this moment, together with <see cref="OwnBytes"/>. What others
    /// use is taken off already.
    /// </summary>
    /// <param name="earlier">What cards of the same tracer that failed still hold.</param>
    long ReadLimit(long earlier);

    /// <summary>Asks how much memory a scene needs, before anything is sent.</summary>
    /// <exception cref="RayTracerException">The scene is above a limit of the driver.</exception>
    CardNeed Measure(CardGeometry geometry);

    /// <summary>Copies a scene to the card and builds its search tree there. Disposing the result releases both.</summary>
    ICardScene Send(CardGeometry geometry, CancellationToken ct);

    /// <summary>Answers a batch. The hits are written only after the card has finished.</summary>
    void Trace(ICardScene scene, RayBatch batch, bool any);

    /// <summary>
    /// Makes the card one that does not answer, from another thread than the one that hangs in it. Does not call the driver.
    /// </summary>
    void GiveUp();
}

/// <summary>A scene on a card. No batch may be on the way when it is disposed.</summary>
internal interface ICardScene : IDisposable
{
    /// <summary>Memory of the card that the scene keeps.</summary>
    long Bytes { get; }
}

/// <summary>Memory of the card that a scene needs at most, which is while its tree is built.</summary>
internal readonly record struct CardNeed(long Greatest);

/// <summary>How a card failed.</summary>
internal enum CardFailure
{
    None,

    /// <summary>The driver reported the loss. Everything on the card can be released.</summary>
    Lost,

    /// <summary>
    /// The card or its driver did not answer in time. It may still use its memory, so nothing of it is ever released.
    /// </summary>
    Silent,

    /// <summary>
    /// The driver reported a batch as done, but its answer had not arrived or was not complete. The card may still work on it,
    /// so nothing of it is ever released either.
    /// </summary>
    Incomplete,
}

internal static class CardFailures
{
    // Reaches the application's clients, so it names no card and no driver.
    public static string Message(this CardFailure failure) => failure switch
    {
        CardFailure.Lost => "The graphics card was lost.",
        CardFailure.Incomplete => "The graphics card gave an incomplete answer.",
        _ => "The graphics card does not answer.",
    };

    /// <summary>Whether the card may still use its memory. Then nothing of it is released, and it stays failed in this way.</summary>
    public static bool MayStillWork(this CardFailure failure) => failure is CardFailure.Silent or CardFailure.Incomplete;

    public static void ThrowIfFailed(this CardFailure failure)
    {
        if (failure != CardFailure.None)
        {
            throw new RayTracerException(failure.Message());
        }
    }
}

/// <summary>What the tests may change; applications get the values below.</summary>
internal sealed record CardSettings
{
    /// <summary>Rays that travel together at most.</summary>
    public const int GreatestBatch = 32_768;

    /// <summary>Batches up to this size are answered by the processor, because the way to the card costs more.</summary>
    public int ProcessorBatch { get; init; } = 1024;

    /// <summary>Batches that are on the way at once.</summary>
    public int BatchesAtOnce { get; init; } = Environment.ProcessorCount;

    /// <summary>
    /// A card that needs longer for one piece of work, or whose driver needs longer for one call, counts as one that does not
    /// answer. The time until a thread has begun the work does not count.
    /// </summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a scene may wait for the memory of the card. After that the processor does better, or a slow receiver of one
    /// image could hold up all others.
    /// </summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How often a scene that waits for memory looks again: another program may give some back without a word.
    /// </summary>
    public TimeSpan MemoryInterval { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// How long an image waits at its end until its scene is released. After that this goes on without it: a driver that hangs
    /// there must not hold up an image that is finished or cancelled.
    /// </summary>
    public TimeSpan Courtesy { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Starts one of the card's threads, or the one that starts a new card. Whoever calls it is held up until the thread runs.
    /// </summary>
    public Action<Thread> StartThread { get; init; } = thread => thread.UnsafeStart();

    /// <summary>How often an image that waits for a new card looks for itself whether it can go on.</summary>
    public TimeSpan LookInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Tells those who wait for an <see cref="Ending"/>. May throw or do nothing.</summary>
    public Action<TaskCompletionSource> Tell { get; init; } = told => told.SetResult();

    /// <summary>Greatest memory of the card that the tracer may use; null for the share of what the driver reports.</summary>
    public long? MaxMemoryBytes { get; init; }

    /// <summary>Whether a card that is emulated in software may be used.</summary>
    public bool AllowSoftware { get; init; }

    /// <summary>Numbers the batches. All cards share it; see <see cref="BatchCounter"/>.</summary>
    public BatchCounter Counter { get; init; } = BatchCounter.Shared;

    /// <summary>Adds up where the time goes, if given.</summary>
    public CardClock? Clock { get; init; }
}

/// <summary>
/// Counts batches for <see cref="BatchProof"/>. A new card can get memory that still holds the answers of an earlier one of
/// the same process. If each card counted for itself, such an answer could pass for a new one.
/// </summary>
/// <param name="last">The number before the first one.</param>
internal sealed class BatchCounter(long last)
{
    private long _last = last;

    // An application can load this library more than once, and then there are several of these. So each begins at a random
    // number out of 2^53, and it is very unlikely that two give the same ones.
    public static BatchCounter Shared { get; } = StartAnywhere();

    public static BatchCounter StartAnywhere() => new(Random.Shared.NextInt64(1L << 53));

    public long Next() => Interlocked.Increment(ref _last);
}

/// <summary>Where the time goes, added up over all calls, in <see cref="System.Diagnostics.Stopwatch"/> ticks.</summary>
internal sealed class CardClock
{
    /// <summary>Copying a scene to the card, without its tree.</summary>
    public long Sending;

    /// <summary>Building the trees.</summary>
    public long Building;

    /// <summary>Copying rays and hits within the main memory.</summary>
    public long Copying;

    /// <summary>From handing a batch to the card until its answer.</summary>
    public long Waiting;

    /// <summary>The part of <see cref="Waiting"/> in which the card traced, in nanoseconds by its own clock.</summary>
    public long TracingNanoseconds;

    public long Batches;

    public long Rays;
}
