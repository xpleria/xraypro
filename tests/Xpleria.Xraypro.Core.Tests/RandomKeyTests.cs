using System.Text.Json;

namespace Xpleria.Xraypro.Core.Tests;

public sealed class RandomKeyTests
{
    // Key words calculated separately from the rule of the design page "Simulation", "How a key is made".
    [Theory]
    [InlineData(0UL, "speckle", 0x5c41a39bu, 0xec4601eau)]
    [InlineData(42UL, "ground targets", 0xabf98353u, 0xadfb266cu)]
    [InlineData(0xfedcba9876543210UL, "speckle", 0x14112077u, 0xb92849c8u)]
    public void KeyOfSeedAndPurpose(ulong seed, string purpose, uint word0, uint word1) =>
        Assert.Equal(new PhiloxKey(word0, word1), RandomKeys.ForPurpose(seed, purpose));

    [Theory]
    [InlineData("")]
    [InlineData("späckle")]
    public void PurposeThatIsNotAsciiTextIsRefused(string purpose) =>
        Assert.ThrowsAny<ArgumentException>(() => RandomKeys.ForPurpose(0, purpose));

    [Fact]
    public void MeasurementKeyTakesPositionThenHeightAndTime()
    {
        var time = new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);

        // IEEE 754 words of 1.0, 2.0 and 4.0 are known; the time enters as UTC ticks.
        PhiloxKey expected = RandomKeys.Derive(
            RandomKeys.Derive(RandomKeys.ForPurpose(7, "speckle"), new PhiloxBlock(0, 0x3ff00000, 0, 0x40000000)),
            new PhiloxBlock(0, 0x40100000, (uint)time.UtcTicks, (uint)(time.UtcTicks >> 32)));

        Assert.Equal(expected, RandomKeys.ForMeasurement(7, "speckle", At(1, 2, 4), time));
    }

    [Fact]
    public void MeasurementKeyIgnoresSignOfZeroAndTimeZone()
    {
        var time = new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
        PhiloxKey key = RandomKeys.ForMeasurement(7, "speckle", At(0, 0, 0), time);

        Assert.Equal(key, RandomKeys.ForMeasurement(7, "speckle", At(-0.0, -0.0, -0.0), time.ToOffset(TimeSpan.FromHours(5))));
        Assert.NotEqual(key, RandomKeys.ForMeasurement(7, "speckle", At(0, 0, 0), time.AddTicks(1)));
        Assert.NotEqual(key, RandomKeys.ForMeasurement(7, "speckle", At(0, 0, double.Epsilon), time));
    }

    [Fact]
    public void SeedIsTextInJson()
    {
        var use = new SeedUse("speckle", ulong.MaxValue);
        string json = JsonSerializer.Serialize(use);

        Assert.Contains($"\"{ulong.MaxValue}\"", json, StringComparison.Ordinal);
        Assert.Equal(use, JsonSerializer.Deserialize<SeedUse>(json));
    }

    private static GeoPosition At(double latitude, double longitude, double height) =>
        new(latitude, longitude, height, VerticalReference.MeanSeaLevel);
}
