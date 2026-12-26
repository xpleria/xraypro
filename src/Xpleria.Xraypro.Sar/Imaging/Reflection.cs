using System.Numerics;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>
/// The direction after a reflection. Used instead of Vector3.Reflect, which rounds once or twice for each number, depending
/// on the version of .NET and on the processor. This always rounds once, so the same request gives the same image.
/// </summary>
internal static class Reflection
{
    /// <param name="direction">Direction of the ray that arrives.</param>
    /// <param name="normal">Normal of the surface, of length 1, on either side.</param>
    public static Vector3 Of(Vector3 direction, Vector3 normal)
    {
        float twice = -2 * ((direction.X * normal.X) + (direction.Y * normal.Y) + (direction.Z * normal.Z));
        return new Vector3(
            MathF.FusedMultiplyAdd(twice, normal.X, direction.X),
            MathF.FusedMultiplyAdd(twice, normal.Y, direction.Y),
            MathF.FusedMultiplyAdd(twice, normal.Z, direction.Z));
    }
}
