namespace Xpleria.Xraypro.Sar.Gpu;

/// <summary>Settings of <see cref="VulkanRayTracer"/>.</summary>
public sealed record VulkanRayTracerOptions
{
    /// <summary>
    /// Part of the name of the card to use, in any case of letters. By default it is the first card that has all that is
    /// needed; separate cards come before those that are part of the processor.
    /// </summary>
    public string? DeviceName { get; init; }

    /// <summary>
    /// Greatest memory of the card that the tracer may use, for all images together. Without it, and as the upper limit for
    /// it, this is 80 % of what the driver says that the application can use; if the driver cannot say so, half of the
    /// card's memory. An image that finds no room is made by the processor.
    /// </summary>
    public long? MaxCardMemoryBytes { get; init; }
}
