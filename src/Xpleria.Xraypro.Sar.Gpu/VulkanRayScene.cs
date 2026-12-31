using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu;

/// <summary>A scene on the card and, for small batches, on the processor.</summary>
/// <param name="card">The card that has the scene.</param>
/// <param name="sent">The scene on the card; null if there is nothing that a ray could hit.</param>
/// <param name="processor">The same scene for the processor.</param>
/// <param name="settings">The settings of the tracer.</param>
/// <param name="started">Called when a call begins. False if the card has failed; the call then does not count.</param>
/// <param name="ended">Called when a call that counts no longer uses the card or the caller's memory.</param>
/// <param name="finished">
/// Called once, when the scene is released, if the card has answered for it and no call failed or was cancelled.
/// </param>
/// <param name="released">Called once, when everything has been released.</param>
internal sealed class VulkanRayScene(
    WatchedCard card, WatchedScene? sent, IRayScene processor, CardSettings settings,
    Func<bool> started, Action ended, Action finished, Action released) : IRayScene
{
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _unused = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _running;
    private volatile bool _hasAnswered;
    private volatile bool _hasFailed;
    private Task? _disposal;

    public int PreferredBatchSize => CardSettings.GreatestBatch;

    // The memory for sending belongs to the tracer, not to the scene.
    public long SizeBytes => processor.SizeBytes;

    public ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct)
    {
        if (hits.Length < rays.Length)
        {
            throw new ArgumentException("There must be room for one hit per ray.", nameof(hits));
        }

        bool counts;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposal is not null, this);

            // One step, so that the tracer never ends between the two.
            counts = started();
            if (counts)
            {
                _running++;
            }
        }

        return RunAsync(rays, hits, query, counts, ct);
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposal is null)
            {
                if (_running == 0)
                {
                    _unused.SetResult();
                }

                _disposal = ReleaseAsync();
            }

            return new ValueTask(_disposal);
        }
    }

    private async ValueTask RunAsync(
        ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, bool counts, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();

            // Always throws if the call does not count, because a card stays failed.
            card.Failure.ThrowIfFailed();
            if (sent is null || rays.Length <= settings.ProcessorBatch)
            {
                // Right even if the card fails meanwhile.
                await processor.TraceAsync(rays, hits, query, ct).ConfigureAwait(false);
                return;
            }

            for (int first = 0, count; first < rays.Length; first += count)
            {
                count = Math.Min(CardSettings.GreatestBatch, rays.Length - first);
                RequireValid(rays.Span.Slice(first, count));
                await card.TraceAsync(sent, rays.Slice(first, count), hits.Slice(first, count), query == RayQuery.AnyHit, ct)
                    .ConfigureAwait(false);
                _hasAnswered = true;
            }
        }
        catch
        {
            _hasFailed = true;
            throw;
        }
        finally
        {
            if (counts)
            {
                ended();
                lock (_gate)
                {
                    if (--_running == 0 && _disposal is not null)
                    {
                        _unused.SetResult();
                    }
                }
            }
        }
    }

    // The processor can still make the image, so this fault of the program is reported like a failure of the tracer. The card
    // has not failed.
    private static void RequireValid(ReadOnlySpan<Ray> rays)
    {
        try
        {
            RayCheck.Require(rays);
        }
        catch (ArgumentException fault)
        {
            throw new RayTracerException("An invalid ray was not sent to the graphics card.", fault);
        }
    }

    private async Task ReleaseAsync()
    {
        await _unused.Task.ConfigureAwait(false);
        if (_hasAnswered && !_hasFailed)
        {
            finished();
        }

        await processor.DisposeAsync().ConfigureAwait(false);
        await Task.WhenAny(ReleaseSentAsync(), Task.Delay(settings.Courtesy)).ConfigureAwait(false);
    }

    // A batch whose call was cancelled may still be on the way, and the driver may hang.
    private async Task ReleaseSentAsync()
    {
        try
        {
            if (sent is not null)
            {
                await card.ReleaseAsync(sent).ConfigureAwait(false);
            }
        }
        finally
        {
            released();
        }
    }
}
