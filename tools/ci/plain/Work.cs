/// <summary>Inputs whose right answers are known without a card.</summary>
internal abstract class Work
{
    public abstract void Fill(ulong seed, Span<uint> inputs);

    /// <summary>The right answer to one input of 8 words, as text if the found one is wrong, or null.</summary>
    public abstract string? Judge(ReadOnlySpan<uint> input, ReadOnlySpan<uint> found);

    protected static ulong Next(ref ulong state)
    {
        // SplitMix64.
        ulong z = state += 0x9E3779B97F4A7C15;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }
}

/// <summary>Whole numbers mixed 256 times: any fault on the way or in the calculation changes the answer.</summary>
internal sealed class PlainWork : Work
{
    public override void Fill(ulong seed, Span<uint> inputs)
    {
        for (int i = 0; i < inputs.Length; i++)
        {
            inputs[i] = (uint)Next(ref seed);
        }
    }

    public override string? Judge(ReadOnlySpan<uint> input, ReadOnlySpan<uint> found)
    {
        Span<uint> right = stackalloc uint[4];
        PlainReference.Hash(input, right);
        return right.SequenceEqual(found) ? null : $"{right[0]:X8} {right[1]:X8} {right[2]:X8} {right[3]:X8}";
    }
}

/// <summary>
/// Rays straight down on flat squares. A ground of 512 x 512 squares of 2 m, each at a height of its own, and above some of
/// them a smaller one. No ray comes near an edge, so the answer can be told from the place alone.
/// </summary>
internal sealed class TreeWork : Work
{
    private const int Side = 512, Small = 20_000, Every = 13;
    private const float From = 200, Margin = 0.05f;

    public float[] GroundCorners { get; } = new float[Side * Side * 12];

    public uint[] GroundIndices { get; } = new uint[Side * Side * 6];

    public float[] SmallCorners { get; } = new float[Small * 12];

    public uint[] SmallIndices { get; } = new uint[Small * 6];

    public TreeWork()
    {
        for (int cell = 0; cell < Side * Side; cell++)
        {
            Square(GroundCorners, GroundIndices, cell, 2 * (cell % Side), 2 * (cell / Side), 2, GroundHeight(cell));
        }

        for (int i = 0; i < Small; i++)
        {
            int cell = i * Every;
            Square(SmallCorners, SmallIndices, i, (2 * (cell % Side)) + 0.5f, (2 * (cell / Side)) + 0.5f, 1, SmallHeight(i));
        }
    }

    private static uint Mix(int value) => ((uint)value * 2654435761u) >> 16;

    private static float GroundHeight(int cell) => Mix(cell) & 63;

    private static float SmallHeight(int i) => 80 + (Mix(i + 7) % 41);

    // The first triangle lies where x is greater than y.
    private static void Square(float[] corners, uint[] indices, int i, float x, float y, float side, float height)
    {
        ReadOnlySpan<float> four = [x, y, height, x + side, y, height, x + side, y + side, height, x, y + side, height];
        four.CopyTo(corners.AsSpan(12 * i));
        uint first = 4 * (uint)i;
        ReadOnlySpan<uint> two = [first, first + 1, first + 2, first, first + 2, first + 3];
        two.CopyTo(indices.AsSpan(6 * i));
    }

    public override void Fill(ulong seed, Span<uint> inputs)
    {
        for (int i = 0; i < inputs.Length; i += 8)
        {
            ulong one = Next(ref seed);
            int cell = (int)(one % (Side * Side));

            // Every other ray goes to a square with a smaller one above it, or few would meet one.
            cell = (one >> 40 & 1) == 0 ? cell : cell % Small * Every;
            float x, y;
            do
            {
                ulong two = Next(ref seed);
                x = (uint)two / 4294967296f * 2;
                y = (uint)(two >> 32) / 4294967296f * 2;
            }
            while (IsNear(x) || IsNear(y) || MathF.Abs(x - y) < 2 * Margin);

            inputs[i] = Bits((2 * (cell % Side)) + x);
            inputs[i + 1] = Bits((2 * (cell / Side)) + y);
            inputs[i + 2] = Bits(From);
            inputs[i + 3] = 0;
            inputs[i + 4] = 0;
            inputs[i + 5] = 0;
            inputs[i + 6] = Bits(-1);

            // One of 16 ends above everything.
            inputs[i + 7] = Bits((one >> 41 & 15) == 0 ? 60 : 500);
        }
    }

    private static bool IsNear(float x) => x < Margin || x > 2 - Margin || MathF.Abs(x - 0.5f) < Margin || MathF.Abs(x - 1.5f) < Margin;

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    public override string? Judge(ReadOnlySpan<uint> input, ReadOnlySpan<uint> found)
    {
        if (BitConverter.UInt32BitsToSingle(input[7]) < From - 120)
        {
            return found.SequenceEqual([0x7F800000u, 0xFFFFFFFFu, 0u, 0u]) ? null : "a miss";
        }

        float east = BitConverter.UInt32BitsToSingle(input[0]), north = BitConverter.UInt32BitsToSingle(input[1]);
        int column = (int)(east / 2), row = (int)(north / 2), cell = (row * Side) + column;
        float x = east - (2 * column), y = north - (2 * row);
        bool isSmall = cell % Every == 0 && cell / Every < Small && x is > 0.5f and < 1.5f && y is > 0.5f and < 1.5f;
        float height = isSmall ? SmallHeight(cell / Every) : GroundHeight(cell);
        uint triangle = (2 * (uint)(isSmall ? cell / Every : cell)) + (x > y ? 0u : 1u), id = (isSmall ? 0u : 1u << 24) | triangle;
        bool isRight = found[1] == id && found[2] == 0 && found[3] == 0
            && MathF.Abs(BitConverter.UInt32BitsToSingle(found[0]) - (From - height)) <= 0.001f;
        return isRight ? null : $"{Bits(From - height):X8} {id:X8} 00000000 00000000";
    }
}
