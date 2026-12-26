using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Xpleria.Xraypro.Geo.Map;

/// <summary>The checksum of a zlib stream (RFC 1950), 16 bytes at a time.</summary>
internal static class Adler32
{
    private const uint Modulus = 65521;

    // A multiple of 16 that is small enough for the sums to stay within 32 bits until the next remainder.
    private const int Run = 5552;

    public static uint Of(ReadOnlySpan<byte> data)
    {
        // How often each of 16 bytes counts in the second sum.
        Vector128<ushort> lowWeights = Vector128.Create((ushort)16, 15, 14, 13, 12, 11, 10, 9);
        Vector128<ushort> highWeights = Vector128.Create((ushort)8, 7, 6, 5, 4, 3, 2, 1);
        uint a = 1;
        uint b = 0;
        while (!data.IsEmpty)
        {
            ReadOnlySpan<byte> run = data[..Math.Min(data.Length, Run)];
            data = data[run.Length..];
            ReadOnlySpan<Vector128<byte>> sixteens = MemoryMarshal.Cast<byte, Vector128<byte>>(run);
            foreach (Vector128<byte> sixteen in sixteens)
            {
                // Neither sum of eight lanes leaves 16 bits.
                (Vector128<ushort> low, Vector128<ushort> high) = Vector128.Widen(sixteen);
                b += (16 * a) + Vector128.Sum((low * lowWeights) + (high * highWeights));
                a += Vector128.Sum(low + high);
            }

            foreach (byte next in run[(sixteens.Length * 16)..])
            {
                a += next;
                b += a;
            }

            a %= Modulus;
            b %= Modulus;
        }

        return (b << 16) | a;
    }
}
