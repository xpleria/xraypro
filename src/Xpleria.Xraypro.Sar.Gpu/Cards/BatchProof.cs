namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>
/// Shows whether the answer to a batch has really arrived. In a trial a driver reported a batch as done whose answer was
/// missing, and without this an older answer in the same memory would pass for the new one.
/// </summary>
/// <remarks>
/// <para>
/// Each batch has a number. It lies behind the rays and goes to the card with them, and it also goes there with the commands.
/// The first ray of each group writes both behind the hits. Before the batch, the memory for the answer is filled with
/// <see cref="Nothing"/>.
/// </para>
/// <para>
/// If the rays do not arrive, the card finds those of an earlier and larger batch in the place behind them. So the last word
/// there is a mark that is not a number: no valid ray holds that as its greatest distance. In a proof the mark lies where a
/// hit has a weight, so an old proof does not pass for a hit either.
/// </para>
/// <para>
/// This shows an answer that is missing as a whole or in part, one of an earlier batch, groups that were not computed, and
/// rays whose end did not arrive. It does not show a wrong tree, a wrong hit, a single ray left out within a group, or a gap
/// in the rays before their end.
/// </para>
/// </remarks>
internal static class BatchProof
{
    /// <summary>Rays handled side by side by one group of the shader.</summary>
    public const int GroupSize = 64;

    /// <summary>All bits set. As a distance or a weight that is not a number, so no hit holds it there.</summary>
    private const uint Nothing = uint.MaxValue;

    // Not a number, with room for 22 bits.
    private const uint NotANumber = 0x7FC00000;

    // The distance of a miss: infinite. The shader writes the same.
    private const uint Infinite = 0x7F800000;

    // Of a hit and of the proof of a group.
    private const int Words = 4;

    public static int Groups(int rays) => (rays + GroupSize - 1) / GroupSize;

    /// <summary>A number that is never 0, which stands for no proof, and never <see cref="Nothing"/>.</summary>
    /// <param name="batch">Counts the batches. The numbers begin again after more than four billion; see <see cref="Mark"/>.</param>
    public static uint Number(long batch) => (uint)((ulong)batch % (Nothing - 1)) + 1;

    /// <summary>The last word behind the rays. It also tells batches with the same number apart.</summary>
    public static uint Mark(long batch) => NotANumber | ((uint)((ulong)batch / (Nothing - 1)) & 0x3FFFFF);

    /// <summary>To be called before the batch, with the memory behind its rays and the memory for its answer.</summary>
    public static void Prepare(Span<uint> behindRays, Span<uint> answer, long batch)
    {
        behindRays.Fill(Number(batch));
        behindRays[^1] = Mark(batch);
        answer.Fill(Nothing);
    }

    /// <summary>Looks at an answer: the hits, then one proof for each group. Null if it is complete.</summary>
    public static string? FindGap(ReadOnlySpan<uint> answer, int rays, long batch)
    {
        uint number = Number(batch), mark = Mark(batch);
        int empty = 0;
        ReadOnlySpan<uint> hits = answer[..(Words * rays)];
        for (int i = 0; i < hits.Length; i += Words)
        {
            // The second word is the number of the triangle, and for a miss that is the same as nothing. So there the others
            // must be those of a miss, or a hit without its number would pass for one.
            bool isComplete = hits[i + 1] == Nothing
                ? hits[i] == Infinite && hits[i + 2] == 0 && hits[i + 3] == 0
                : hits[i] != Nothing && (hits[i + 2] & NotANumber) != NotANumber && hits[i + 3] != Nothing;
            empty += isComplete ? 0 : 1;
        }

        int groups = Groups(rays), missing = 0, foreign = 0, older = 0;
        for (int i = 0; i < groups; i++)
        {
            ReadOnlySpan<uint> proof = answer.Slice(Words * (rays + i), Words);
            if (proof.Contains(Nothing))
            {
                missing++;
            }
            else if (proof[0] != number || proof[3] != i)
            {
                foreign++;
            }
            else if (proof[1] != number || proof[2] != mark)
            {
                older++;
            }
        }

        return empty + missing + foreign + older == 0
            ? null
            : $"Batch {batch}: {empty} of {rays} hits are empty; of {groups} groups {missing} have no proof, "
                + $"{foreign} have that of another batch, and {older} saw rays of another batch.";
    }
}
