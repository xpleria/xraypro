using Xunit;

namespace Xpleria.Xraypro.Core.Tests;

public sealed class PhiloxReferenceTests
{
    // Random123 v1.14.0 tests/kat_vectors, Philox 4x32-10; words in printed order.
    public static TheoryData<PhiloxKey, PhiloxBlock, PhiloxBlock> Vectors => new()
    {
        { new(0, 0), new(0, 0, 0, 0), new(0x6627e8d5, 0xe169c58d, 0xbc57ac4c, 0x9b00dbd8) },
        { new(0xffffffff, 0xffffffff), new(0xffffffff, 0xffffffff, 0xffffffff, 0xffffffff), new(0x408f276d, 0x41c83b0e, 0xa20bc7c6, 0x6d5451fd) },
        { new(0xa4093822, 0x299f31d0), new(0x243f6a88, 0x85a308d3, 0x13198a2e, 0x03707344), new(0xd16cfe09, 0x94fdcceb, 0x5001e420, 0x24126ea1) },
    };

    [Theory]
    [MemberData(nameof(Vectors))]
    public void PublishedVector(PhiloxKey key, PhiloxBlock counter, PhiloxBlock expected) =>
        Assert.Equal(expected, Philox.Generate(key, counter));

    [Fact]
    public void CorruptedKeyDoesNotMatchVector() =>
        Assert.NotEqual(new PhiloxBlock(0x6627e8d5, 0xe169c58d, 0xbc57ac4c, 0x9b00dbd8),
            Philox.Generate(new PhiloxKey(1, 0), new PhiloxBlock(0, 0, 0, 0)));
}
