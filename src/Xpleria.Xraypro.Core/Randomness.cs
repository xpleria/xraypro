namespace Xpleria.Xraypro.Core;

/// <summary>A seed that had an influence on a result, and what it drove.</summary>
/// <param name="Purpose">What the seed drove, for example "speckle".</param>
/// <param name="Value">The seed; text in JSON, because it can exceed what a JavaScript number holds.</param>
public sealed record SeedUse(
    string Purpose,
    [property: System.Text.Json.Serialization.JsonNumberHandling(
        System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString
        | System.Text.Json.Serialization.JsonNumberHandling.WriteAsString)]
    ulong Value);

/// <summary>Key of the generator: two 32-bit words.</summary>
/// <param name="Word0">First word.</param>
/// <param name="Word1">Second word.</param>
public readonly record struct PhiloxKey(uint Word0, uint Word1);

/// <summary>Counter or output of the generator: four 32-bit words.</summary>
/// <param name="Word0">First word.</param>
/// <param name="Word1">Second word.</param>
/// <param name="Word2">Third word.</param>
/// <param name="Word3">Fourth word.</param>
public readonly record struct PhiloxBlock(uint Word0, uint Word1, uint Word2, uint Word3);

/// <summary>
/// The counter-based generator Philox 4x32-10 of Salmon, Moraes, Dror and Shaw, "Parallel random numbers:
/// as easy as 1, 2, 3", SC11 (2011). The same key and counter give the same words on every system, in any
/// order and on any number of threads.
/// A signed number, such as a row counted from an anchor, enters a counter word as <c>unchecked((uint)row)</c>.
/// </summary>
public static class Philox
{
    // Multipliers and key increments from the paper.
    private const uint Multiplier0 = 0xD2511F53;
    private const uint Multiplier1 = 0xCD9E8D57;
    private const uint Weyl0 = 0x9E3779B9;
    private const uint Weyl1 = 0xBB67AE85;
    private const int Rounds = 10;

    /// <summary>The four random words that belong to a key and a counter.</summary>
    public static PhiloxBlock Generate(PhiloxKey key, PhiloxBlock counter)
    {
        (uint k0, uint k1) = key;
        (uint c0, uint c1, uint c2, uint c3) = counter;
        for (int round = 0; round < Rounds; round++)
        {
            ulong product0 = (ulong)Multiplier0 * c0;
            ulong product1 = (ulong)Multiplier1 * c2;
            (c0, c1, c2, c3) = (
                (uint)(product1 >> 32) ^ c1 ^ k0,
                (uint)product1,
                (uint)(product0 >> 32) ^ c3 ^ k1,
                (uint)product0);
            k0 = unchecked(k0 + Weyl0);
            k1 = unchecked(k1 + Weyl1);
        }

        return new PhiloxBlock(c0, c1, c2, c3);
    }
}
