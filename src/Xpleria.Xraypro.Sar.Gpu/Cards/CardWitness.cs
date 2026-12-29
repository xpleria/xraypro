using System.Collections.Concurrent;

namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>
/// Shows that something got lost on the way to the card and back, and in what state the answer is. Only for trials: it reports, and changes
/// no answer.
/// </summary>
/// <remarks>
/// <para>
/// Each batch has a number of its own. It lies behind the rays and goes to the card with them, and it also goes there with the
/// commands. The first ray of each group of 64 writes both behind the hits. Before the batch the place for the answer in main
/// memory is filled with <see cref="Nothing"/>, which no hit holds.
/// </para>
/// <para>
/// This shows an answer that did not come or came in part, one of an earlier batch, groups that were not computed, and rays
/// whose end did not arrive. It does not show a wrong tree, a wrong calculation, a single ray left out within a group, or a
/// gap in the rays before their end. <see cref="ReadsBack"/> closes the last of these gaps. Why something is missing it does
/// not say: an older answer may never have been replaced on the card, or only not be visible here yet.
/// </para>
/// </remarks>
internal sealed class CardWitness
{
    /// <summary>All bits set: as a distance or a weight it is not a number.</summary>
    public const uint Nothing = uint.MaxValue;

    private const int GroupSize = 64;

    private int _number;
    private long _batches;
    private int _open;
    private volatile bool _hasGap;

    /// <summary>Whether rays and scenes are also copied back from the card and compared. This changes the times a lot.</summary>
    public bool ReadsBack { get; init; }

    /// <summary>Waits before an answer that is not complete is looked at once more.</summary>
    public Action WaitForMore { get; init; } = () => Thread.Sleep(100);

    /// <summary>
    /// Whether the card gets no more batches after an answer that was not complete. If the driver reported the end too early, the
    /// card may still use that batch's memory, so its place is not used again either.
    /// </summary>
    public bool StopsAtFinding { get; init; }

    /// <summary>Whether an answer was not complete.</summary>
    public bool HasStopped => _hasGap && StopsAtFinding;

    /// <summary>To be called before anything else is done about such an answer, and <see cref="Noted"/> when that is done.</summary>
    public void Stop()
    {
        Interlocked.Increment(ref _open);
        _hasGap = true;
    }

    /// <summary>The finding is saved and in <see cref="Findings"/>.</summary>
    public void Noted() => Interlocked.Decrement(ref _open);

    /// <summary>Waits until every finding is noted. A stop can end the image on other threads before that.</summary>
    public bool WaitUntilNoted(TimeSpan limit) => SpinWait.SpinUntil(() => Volatile.Read(ref _open) == 0, limit);

    /// <summary>
    /// Gets a batch at the moment something was found, before anything else happens to its memory: its name, what was sent with the
    /// number behind it, what was read back, the answer as it was first seen, the number of rays, and whether any hit was asked
    /// for. For a piece of a scene the answer is empty and the number of rays 0.
    /// </summary>
    public Action<string, byte[], byte[], uint[], int, bool>? Keep { get; init; }

    /// <summary>Hands something to <see cref="Keep"/>. Says why if that failed, so that the finding itself is never lost.</summary>
    public string TryKeep(string name, byte[] sent, byte[] back, uint[] answer, int count, bool any)
    {
        try
        {
            Keep?.Invoke(name, sent, back, answer, count, any);
            return "";
        }
        catch (Exception exception)
        {
            return "; not saved: " + exception.Message;
        }
    }

    /// <summary>Batches that were checked.</summary>
    public long Batches => Interlocked.Read(ref _batches);

    /// <summary>What was found, one line each.</summary>
    public ConcurrentQueue<string> Findings { get; } = new();

    /// <summary>
    /// Lets the card in use copy a number, waits for it, and says how that ended. For the moment after the last batch of an
    /// image: a loss that nobody has reported yet should show here, but Vulkan does not promise it.
    /// </summary>
    public Func<string> Ask { get; set; } = () => "There is no card.";

    /// <summary>A new number, never 0 and never <see cref="Nothing"/>.</summary>
    public uint Next() => (uint)Interlocked.Increment(ref _number) & 0x7FFFFFFF;

    /// <summary>Notes a batch, and what was found in it, if anything.</summary>
    public void Note(string batch, params ReadOnlySpan<string?> findings)
    {
        Interlocked.Increment(ref _batches);
        foreach (string? finding in findings)
        {
            if (finding is not null)
            {
                Findings.Enqueue($"{batch}: {finding}");
            }
        }
    }

    /// <summary>Looks at an answer: four words for each hit, then four for each group. Null if it is complete.</summary>
    public static string? Check(ReadOnlySpan<uint> words, int count, uint number)
    {
        int hits = 0, firstHit = -1;
        for (int i = 0; i < count; i++)
        {
            if (words[4 * i] == Nothing || words[(4 * i) + 2] == Nothing || words[(4 * i) + 3] == Nothing)
            {
                hits++;
                firstHit = firstHit < 0 ? i : firstHit;
            }
        }

        int groups = (count + GroupSize - 1) / GroupSize, missing = 0, old = 0, rays = 0;
        uint oldNumber = 0, oldRays = 0;
        for (int i = 0; i < groups; i++)
        {
            ReadOnlySpan<uint> proof = words.Slice(4 * (count + i), 4);
            if (proof.Contains(Nothing))
            {
                missing++;
            }
            else if (proof[0] != number || proof[3] != i)
            {
                old++;
                oldNumber = proof[0];
            }
            else if (proof[1] != number || proof[2] != number)
            {
                rays++;
                oldRays = proof[1] != number ? proof[1] : proof[2];
            }
        }

        if (hits + missing + old + rays == 0)
        {
            return null;
        }

        var parts = new List<string>();
        if (hits + missing > 0)
        {
            parts.Add($"still empty: {hits} of {count} hits, the first is {firstHit}, and {missing} of {groups} proofs");
        }

        if (old > 0)
        {
            parts.Add($"of another batch: {old} of {groups} proofs, one has the number {oldNumber}");
        }

        if (rays > 0)
        {
            parts.Add($"rays of another batch: seen by {rays} of {groups} groups, one has the number {oldRays}");
        }

        return string.Join("; ", parts);
    }

    /// <summary>Compares what was sent with what came back. Null if they are the same.</summary>
    public static string? Compare(ReadOnlySpan<byte> sent, ReadOnlySpan<byte> back)
    {
        int first = sent.CommonPrefixLength(back);
        if (first == sent.Length)
        {
            return null;
        }

        int different = 0;
        for (int i = first; i < sent.Length; i++)
        {
            different += sent[i] != back[i] ? 1 : 0;
        }

        return $"{different} of {sent.Length} bytes came back different, the first is {first}";
    }
}
