// CPU reference for the 32-byte input and 16-byte output of plain.comp.
internal static class PlainReference
{
    internal static void Hash(ReadOnlySpan<uint> words, Span<uint> result)
    {
        if (words.Length < 8 || result.Length < 4)
            throw new ArgumentException("Eight input words and four output words are required.");

        unchecked
        {
            uint a = 0x243f6a88u, b = 0x85a308d3u, c = 0x13198a2eu, d = 0x03707344u;
            for (uint r = 0; r < 64; r++)
            {
                uint w = words[(int)(r & 7)];
                a = Mix(a, w ^ d, r);
                b = Mix(b, w ^ a, r);
                c = Mix(c, w ^ b, r);
                d = Mix(d, w ^ c, r);
            }
            result[0] = a; result[1] = b; result[2] = c; result[3] = d;
        }
    }

    private static uint Mix(uint x, uint y, uint round)
    {
        unchecked
        {
            x += y + 0x9e3779b9u + round;
            x ^= x >> 16;
            x *= 0x85ebca6bu;
            x ^= x >> 13;
            x *= 0xc2b2ae35u;
            return x ^ (x >> 16);
        }
    }
}
