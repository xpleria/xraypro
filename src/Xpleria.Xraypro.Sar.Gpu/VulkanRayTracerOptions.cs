namespace Xpleria.Xraypro.Sar.Gpu;

/// <summary>Settings of <see cref="VulkanRayTracer"/>.</summary>
public sealed record VulkanRayTracerOptions
{
    /// <summary>
    /// Part of the name of the card to use, in any case of letters. By default it is the first card that has all that is
    /// needed; separate cards come before those that are part of the processor.
    /// </summary>
    public string? DeviceName { get; init; }
}
