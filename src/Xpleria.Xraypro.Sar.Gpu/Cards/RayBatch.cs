using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>
/// Rays and hits that belong to a caller, lent for one batch. The caller can take them back at any moment, also while the
/// batch is still on its way; from then on nobody touches them.
/// </summary>
internal sealed class RayBatch(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits)
{
    // Held only while something is copied, never during a call of the driver.
    private readonly Lock _gate = new();
    private bool _isBack;

    public int Count => rays.Length;

    public void CopyRaysTo(Span<Ray> target)
    {
        lock (_gate)
        {
            RequireLent();
            rays.Span.CopyTo(target);
        }
    }

    public void CopyHitsFrom(ReadOnlySpan<RayHit> source)
    {
        lock (_gate)
        {
            RequireLent();
            source.CopyTo(hits.Span);
        }
    }

    public void TakeBack()
    {
        lock (_gate)
        {
            _isBack = true;
        }
    }

    // Nobody waits for the answer any more, so this only ends the work early.
    private void RequireLent()
    {
        if (_isBack)
        {
            throw new OperationCanceledException();
        }
    }
}
