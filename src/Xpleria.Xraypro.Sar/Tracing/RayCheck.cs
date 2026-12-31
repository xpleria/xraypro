namespace Xpleria.Xraypro.Sar.Tracing;

/// <summary>Finds rays that break the contract. <c>Sar.Gpu</c> compiles this file too.</summary>
internal static class RayCheck
{
    /// <summary>For a ray that the processor traces. In checked builds only.</summary>
    [System.Diagnostics.Conditional("DEBUG")]
    public static void Require(in Ray ray)
    {
        if (!IsValid(ray))
        {
            Refuse(ray);
        }
    }

    /// <summary>
    /// For rays that go to a card, in every build: what a card does with an invalid ray is not defined, and it can be lost.
    /// </summary>
    public static void Require(ReadOnlySpan<Ray> rays)
    {
        foreach (ref readonly Ray ray in rays)
        {
            if (!IsValid(ray))
            {
                Refuse(ray);
            }
        }
    }

    // Written so that NaN fails every condition.
    private static bool IsValid(in Ray ray) =>
        float.IsFinite(ray.Origin.X) && float.IsFinite(ray.Origin.Y) && float.IsFinite(ray.Origin.Z)
        && Math.Abs(ray.Direction.Length() - 1) <= 2e-6f
        && ray.MinimumDistance >= 0 && float.IsFinite(ray.MinimumDistance) && float.IsFinite(ray.MaximumDistance);

    private static void Refuse(in Ray ray) => throw new ArgumentException($"Not a valid ray: {ray}.");
}
