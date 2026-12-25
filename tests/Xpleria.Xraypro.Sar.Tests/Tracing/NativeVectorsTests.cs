using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests.Tracing;

/// <summary>The box test relies on these results, and .NET 8 gets them from the module's own definition.</summary>
public sealed class NativeVectorsTests
{
    [Fact]
    public void Second_value_wins_for_NaN_and_for_two_zeros_on_x86()
    {
        Assert.SkipUnless(Sse.IsSupported, "Other processors choose differently.");
        Vector128<float> left = Vector128.Create(float.NaN, 1, 0f, -0f);
        Vector128<float> right = Vector128.Create(1, float.NaN, -0f, 0f);

        Assert.Equal(right.AsInt32(), Vector128.MaxNative(left, right).AsInt32());
        Assert.Equal(right.AsInt32(), Vector128.MinNative(left, right).AsInt32());
    }

    [Fact]
    public void Numbers_are_compared_and_moved_as_named()
    {
        Vector128<float> left = Vector128.Create(1f, -2, 3, float.NegativeInfinity);
        Vector128<float> right = Vector128.Create(2f, -3, 3, 0);

        Assert.Equal(Vector128.Create(2f, -2, 3, 0), Vector128.MaxNative(left, right));
        Assert.Equal(Vector128.Create(1f, -3, 3, float.NegativeInfinity), Vector128.MinNative(left, right));
        Assert.Equal(Vector128.Create(3f, 1, -2, float.NegativeInfinity), Vector128.ShuffleNative(left, Vector128.Create(2, 0, 1, 3)));
    }
}
