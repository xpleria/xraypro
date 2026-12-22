namespace Xpleria.Xraypro.Sar.Tracing;

/// <summary>
/// Traces rays on the processor. Both methods work on the calling thread and have finished when they return; callers use
/// several cores by tracing several batches at the same time. Of two surfaces at the same distance, the one with the
/// lower number is hit.
/// </summary>
public sealed class ProcessorRayTracer : IRayTracer
{
    /// <inheritdoc/>
    public string Name => "processor/1";

    /// <inheritdoc/>
    public ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        return ct.IsCancellationRequested
            ? ValueTask.FromCanceled<IRayScene>(ct)
            : ValueTask.FromResult(ReportLackOfMemory<IRayScene>(() => new ProcessorRayScene(geometry, ct)));
    }

    internal static T ReportLackOfMemory<T>(Func<T> prepare)
    {
        try
        {
            return prepare();
        }
        catch (OutOfMemoryException exception)
        {
            throw new RayTracerException("There is not enough memory for the search structures of the scene.", exception);
        }
    }
}
