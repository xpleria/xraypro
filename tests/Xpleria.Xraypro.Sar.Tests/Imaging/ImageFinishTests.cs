using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

/// <summary>Noise floor, resolution and speckle, without a scene.</summary>
public sealed class ImageFinishTests
{
    private static readonly PhiloxKey Key = RandomKeys.ForPurpose(7, "speckle");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A picture whose values are given by the place in the grid of the series.</summary>
    private sealed class Picture(int firstRow, int firstColumn, int columns, Func<int, int, float> value) : IPixelRows
    {
        public int Columns => columns;

        public void Read(int row, Span<float> values, Span<byte> states)
        {
            for (int i = 0; i < columns; i++)
            {
                values[i] = value(firstRow + row, firstColumn + i);
                states[i] = (byte)((firstRow + row + firstColumn + i) & 1);
            }
        }
    }

    /// <summary>One part of the grid of a series, finished.</summary>
    private static async Task<(float[] Values, byte[] States)> Finish(
        int firstRow, int firstColumn, int rows, int columns, Func<int, int, float> value,
        double resolution = 1.5, double noise = 0, PhiloxKey? key = null, int looks = 4, int block = 32, int cores = 4)
    {
        int border = ImageFinish.Border(resolution);
        var finish = new ImageFinish(rows, columns, firstRow, firstColumn, resolution, noise, key, looks);
        using var shared = new SemaphoreSlim(cores);
        finish.Share(shared);
        var picture = new Picture(firstRow - border, firstColumn - border, columns + (2 * border), value);
        (float[] values, byte[] states) = (new float[rows * columns], new byte[rows * columns]);
        int given = 0;
        for (int row = 0; row < rows + (2 * border); row += block)
        {
            (int first, int count) = await finish.TakeAsync(picture, row, Math.Min(block, rows + (2 * border) - row), Token);
            Assert.True(count == 0 || first == given);
            for (int i = first; i < first + count; i++)
            {
                finish.Read(i, values.AsSpan(i * columns, columns), states.AsSpan(i * columns, columns));
            }

            given += count;
        }

        Assert.Equal(rows, given);
        Assert.Equal(cores, shared.CurrentCount);
        return (values, states);
    }

    [Theory]
    [InlineData(1, 1, 0.199)]
    [InlineData(1.5, 4, 0.539)]
    [InlineData(1.5, 3, 0.539)]
    [InlineData(2, 4, 0.707)]
    public async Task SpeckleOnAnEvenAreaHasTheKnownStatistics(double resolution, int looks, double neighbours)
    {
        // Mean 0.15 + 0.05, relative spread 1 / sqrt(looks), and the likeness of neighbours that the filter's weights give.
        const int Side = 600;
        (float[] values, _) = await Finish(-250, 40, Side, Side, (_, _) => 0.15f, resolution, 0.05, Key, looks);
        double mean = values.Average(value => (double)value);
        double variance = values.Average(value => (value - mean) * (value - mean));
        Assert.InRange(mean, 0.197, 0.203);
        Assert.InRange(Math.Sqrt(variance) / mean * Math.Sqrt(looks), 0.98, 1.02);
        Assert.InRange(Likeness(0, 1), neighbours - 0.02, neighbours + 0.02);
        Assert.InRange(Likeness(1, 0), neighbours - 0.02, neighbours + 0.02);

        // Beyond the filter's reach nothing is left of it.
        Assert.InRange(Likeness(0, (4 * (int)Math.Ceiling(resolution)) + 1), -0.02, 0.02);

        double Likeness(int down, int right)
        {
            double sum = 0;
            for (int row = 0; row < Side - down; row++)
            {
                for (int column = 0; column < Side - right; column++)
                {
                    sum += (values[(row * Side) + column] - mean) * (values[((row + down) * Side) + column + right] - mean);
                }
            }

            return sum / ((Side - down) * (Side - right)) / variance;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APartOfThePictureHasTheSameBitsAsTheWhole(bool speckle)
    {
        // Uneven sizes, so that the values that are calculated together fall differently.
        PhiloxKey? key = speckle ? Key : null;
        (float[] whole, byte[] states) = await Finish(-60, -45, 130, 101, Uneven, 2.3, 0.01, key, 3);
        (float[] part, byte[] partStates) = await Finish(-13, -8, 70, 37, Uneven, 2.3, 0.01, key, 3, block: 5, cores: 1);
        for (int row = 0; row < 70; row++)
        {
            int start = ((row + 47) * 101) + 37;
            Assert.True(whole.AsSpan(start, 37).SequenceEqual(part.AsSpan(row * 37, 37)), $"row {row}");
            Assert.True(states.AsSpan(start, 37).SequenceEqual(partStates.AsSpan(row * 37, 37)), $"states of row {row}");
        }

        static float Uneven(int row, int column) => 1 + MathF.Sin((row * 0.7f) + (column * 1.3f));
    }

    [Fact]
    public async Task WithoutSpeckleAPointGetsTheResolutionAsItsWidth()
    {
        // At 4 pixels the value 2 pixels beside the point is half of that at the point, in both directions.
        (float[] values, _) = await Finish(0, 0, 41, 41, (row, column) => row == 20 && column == 20 ? 1 : 0, 4);
        float top = values[(20 * 41) + 20];
        Assert.Equal(0.5, values[(20 * 41) + 22] / top, 1e-5);
        Assert.Equal(0.5, values[(18 * 41) + 20] / top, 1e-5);
        Assert.Equal(1, values.Sum(value => (double)value), 1e-5);
    }

    [Fact]
    public async Task ResolutionZeroLeavesThePixelsAndAddsTheNoise()
    {
        (float[] values, _) = await Finish(3, 5, 40, 40, (row, column) => row * column, 0, 0.25);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal((((i / 40) + 3) * ((i % 40) + 5)) + 0.25f, values[i]);
        }
    }

    [Fact]
    public async Task AnotherKeyGivesAnotherPattern()
    {
        (float[] one, _) = await Finish(0, 0, 40, 40, (_, _) => 1, key: Key);
        (float[] other, _) = await Finish(0, 0, 40, 40, (_, _) => 1, key: RandomKeys.ForPurpose(8, "speckle"));
        Assert.InRange(one.Zip(other).Count(pair => pair.First == pair.Second), 0, 5);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheWeightsKeepTheMean(bool speckle)
    {
        float[] weights = ImageFinish.Weights(1.5, speckle);
        Assert.Equal(7, weights.Length);
        Assert.Equal(1, weights.Sum(weight => speckle ? (double)weight * weight : weight), 1e-6);
    }
}
