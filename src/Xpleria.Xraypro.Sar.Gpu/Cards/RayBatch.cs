using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>
/// Rays and hits that belong to a caller, lent for one batch. The caller can take them back at any moment, also while the
/// batch is still on its way; from then on nobody touches them.
/// </summary>
internal sealed class RayBatch
{
    // Held only while something is copied, never during a call of the driver.
    private readonly Lock _gate = new();
    private ReadOnlyMemory<Ray> _rays;
    private Memory<RayHit> _hits;
    private bool _isBack;

    public RayBatch(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits) => (_rays, _hits, Count) = (rays, hits, rays.Length);

    public int Count { get; }

    public void CopyRaysTo(Span<Ray> target)
    {
        lock (_gate)
        {
            RequireLent();
            _rays.Span.CopyTo(target);
        }
    }

    public void CopyHitsFrom(ReadOnlySpan<RayHit> source)
    {
        lock (_gate)
        {
            RequireLent();
            source.CopyTo(_hits.Span);
        }
    }

    public void TakeBack()
    {
        lock (_gate)
        {
            _isBack = true;

            // A thread that hangs keeps this object for ever, but not the caller's memory.
            (_rays, _hits) = (default, default);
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
