namespace Xpleria.Xraypro.Sar.Tracing;

/// <summary>
/// A geometry that is ready for rays. Several calls of <see cref="TraceAsync"/> may run at the same time.
/// Disposing refuses new calls, waits for running ones and then frees the scene.
/// </summary>
public interface IRayScene : IAsyncDisposable
{
    /// <summary>The batch size that suits the tracer. Any other size is valid too.</summary>
    int PreferredBatchSize { get; }

    /// <summary>
    /// Main memory that the prepared scene keeps, without the geometry it was made from. It counts toward the limit for
    /// an image.
    /// </summary>
    long SizeBytes { get; }

    /// <summary>
    /// Traces a batch: <c>hits[i]</c> belongs to <c>rays[i]</c>. Until the returned task has completed, also after a
    /// cancellation, both memories belong to the tracer; afterwards it never touches them again. If a memory has code of its
    /// own, such as a <see cref="System.Buffers.MemoryManager{T}"/>, that code must not block, because a call waits for it
    /// even after a cancellation.
    /// </summary>
    /// <param name="rays">The rays.</param>
    /// <param name="hits">Receives the hits; at least as long as <paramref name="rays"/>. The rest is not touched.</param>
    /// <param name="query">What to look for.</param>
    /// <param name="ct">Cancels the call; the contents of <paramref name="hits"/> are then undefined.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="hits"/> is shorter than <paramref name="rays"/>, or the processor version has found
    /// an invalid ray. It looks for one in checked builds only.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The scene has been disposed.</exception>
    /// <exception cref="OperationCanceledException">The call was cancelled.</exception>
    /// <exception cref="RayTracerException">
    /// The tracer failed, or it did not send a part with an invalid ray to the graphics card; the contents of <paramref name="hits"/> are
    /// undefined.
    /// </exception>
    ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct);
}
