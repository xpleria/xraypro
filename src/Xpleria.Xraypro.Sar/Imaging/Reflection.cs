using System.Numerics;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>
/// The direction after a reflection. Used instead of Vector3.Reflect, which rounds once per number in .NET 10 and twice in
/// .NET 8, so that the same request gives the same image on both.
/// </summary>
internal static class Reflection
{
    /// <param name="direction">Direction of the ray that arrives.</param>
    /// <param name="normal">Normal of the surface, of length 1, on either side.</param>
    public static Vector3 Of(Vector3 direction, Vector3 normal)
    {
#if NET10_0_OR_GREATER
        return Vector3.Reflect(direction, normal);
#else
        float twice = -2 * Vector3.Dot(direction, normal);
        return new Vector3(
            MathF.FusedMultiplyAdd(twice, normal.X, direction.X),
            MathF.FusedMultiplyAdd(twice, normal.Y, direction.Y),
            MathF.FusedMultiplyAdd(twice, normal.Z, direction.Z));
#endif
    }
}
