namespace Xpleria.Xraypro.Shared;

/// <summary>
/// Sine and cosine of one angle, compiled into every module. The modules use this and not the methods of Math and MathF:
/// in .NET 10 those give exactly the results of Sin and Cos, in .NET 8 they may differ in the last bits. Positions go into
/// the keys of random numbers, so one bit there gives other noise.
/// </summary>
internal static class Trigonometry
{
    public static (double Sin, double Cos) SinCos(double radians) =>
#if NET10_0_OR_GREATER
        Math.SinCos(radians);
#else
        (Math.Sin(radians), Math.Cos(radians));
#endif

    public static (float Sin, float Cos) SinCos(float radians) =>
#if NET10_0_OR_GREATER
        MathF.SinCos(radians);
#else
        (MathF.Sin(radians), MathF.Cos(radians));
#endif
}
