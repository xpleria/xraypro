using System.Numerics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using Xpleria.Xraypro.Sar.Imaging;

namespace Xpleria.Xraypro.Sar.Tests.Imaging;

public sealed class ReflectionTests
{
    [Fact]
    public void Reflection_has_the_same_bits_in_every_supported_version()
    {
        // Without this instruction .NET 10 rounds twice as well.
        Assert.SkipUnless(Fma.IsSupported || AdvSimd.IsSupported, "The processor cannot multiply and add with one rounding.");

        var random = new Random(3);
        float Next() => (random.NextSingle() * 2) - 1;
        for (int i = 0; i < 100_000; i++)
        {
            Vector3 direction = Vector3.Normalize(new Vector3(Next(), Next(), Next()));
            Vector3 normal = Vector3.Normalize(new Vector3(Next(), Next(), Next()));
            float twice = -2 * ((direction.X * normal.X) + (direction.Y * normal.Y) + (direction.Z * normal.Z));
            var expected = new Vector3(
                MathF.FusedMultiplyAdd(twice, normal.X, direction.X),
                MathF.FusedMultiplyAdd(twice, normal.Y, direction.Y),
                MathF.FusedMultiplyAdd(twice, normal.Z, direction.Z));
            Assert.Equal(expected, Reflection.Of(direction, normal));
        }
    }
}
