namespace Xpleria.Xraypro.Sar.Tracing;

/// <summary>Finds rays that break the contract, in checked builds only. <c>Sar.Gpu</c> compiles this file too.</summary>
internal static class RayCheck
{
    [System.Diagnostics.Conditional("DEBUG")]
    public static void Require(in Ray ray)
    {
        // Written so that NaN fails every condition.
        bool valid = float.IsFinite(ray.Origin.X) && float.IsFinite(ray.Origin.Y) && float.IsFinite(ray.Origin.Z)
            && Math.Abs(ray.Direction.Length() - 1) <= 2e-6f
            && ray.MinimumDistance >= 0 && float.IsFinite(ray.MinimumDistance) && float.IsFinite(ray.MaximumDistance);
        if (!valid)
        {
            throw new ArgumentException($"Not a valid ray: {ray}.");
        }
    }

    [System.Diagnostics.Conditional("DEBUG")]
    public static void Require(ReadOnlySpan<Ray> rays)
    {
        foreach (ref readonly Ray ray in rays)
        {
            Require(ray);
        }
    }
}
