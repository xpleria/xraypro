using Silk.NET.Vulkan;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu;

/// <summary>
/// Traces rays on a graphics card through Vulkan. Make one when the application starts, use it for all imagers, and
/// dispose it after them.
/// </summary>
public sealed class VulkanRayTracer : IRayTracer, IAsyncDisposable, IDisposable
{
    private readonly ProcessorRayTracer _processor = new();
    private readonly CardSettings _settings;

    // Batches that are on the way at once, and scenes that are sent at once. The card has memory for no more.
    private readonly SemaphoreSlim _batches;
    private readonly SemaphoreSlim _sending = new(1);

    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ICard? _card;
    private string? _reason;
    private int _scenes;
    private bool _isSilent;
    private bool _disposed;

    /// <summary>
    /// Starts the card, which takes a moment. Without a suitable card this does not throw; <see cref="UnavailableReason"/>
    /// then says why, and preparing a scene fails.
    /// </summary>
    /// <param name="options">Settings; null means the defaults.</param>
    public VulkanRayTracer(VulkanRayTracerOptions? options = null)
        : this(new CardSettings(), settings => new VulkanCard(Vk.GetApi, options?.DeviceName, settings))
    {
    }

    internal VulkanRayTracer(CardSettings settings, Func<CardSettings, ICard> start)
    {
        _settings = settings;
        _batches = new SemaphoreSlim(settings.BatchesAtOnce);
        try
        {
            _card = start(settings);
            DeviceName = _card.Name;
        }
        catch (RayTracerException exception)
        {
            _reason = exception.Message;
        }
    }

    /// <inheritdoc/>
    public string Name => "vulkan/1";

    /// <summary>The card and its driver, for the application's log; null if there is no suitable card.</summary>
    public string? DeviceName { get; }

    /// <summary>Why the card cannot be used; null while it can.</summary>
    public string? UnavailableReason
    {
        get
        {
            lock (_gate)
            {
                return _reason ?? (_card is { Failure: not CardFailure.None } card ? card.Failure.Message() : null);
            }
        }
    }

    /// <inheritdoc/>
    /// <exception cref="ObjectDisposedException">The tracer has been disposed.</exception>
    public async ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ct.ThrowIfCancellationRequested();
        ICard card = Enter();
        try
        {
            return await PrepareAsync(card, geometry, ct).ConfigureAwait(false);
        }
        catch
        {
            Leave();
            throw;
        }
    }

    /// <summary>
    /// Refuses new scenes, waits until those in use are released, and releases the card. A second call waits for the same
    /// end.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _disposed = true;
            ReleaseIfUnused();
        }

        return new ValueTask(_ended.Task);
    }

    /// <summary>The same as <see cref="DisposeAsync"/>; the calling thread waits.</summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private ICard Enter()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_card is null)
            {
                throw new RayTracerException(_reason!);
            }

            _card.Failure.ThrowIfFailed();
            _scenes++;
            return _card;
        }
    }

    private void Leave()
    {
        lock (_gate)
        {
            _scenes--;
            ReleaseIfUnused();
        }
    }

    private void ReleaseIfPossible()
    {
        lock (_gate)
        {
            ReleaseIfUnused();
        }
    }

    // Called inside the lock, so that nobody sees the end of the tracer before the card is released.
    private void ReleaseIfUnused()
    {
        // Of a card that does not answer nothing is released, so nobody has to wait for its scenes either.
        _isSilent |= _card?.Failure == CardFailure.Silent;
        if (_scenes > 0 && !_isSilent)
        {
            return;
        }

        if (_card is { } card && (_disposed || card.Failure != CardFailure.None))
        {
            _reason = card.Failure == CardFailure.None ? "The tracer has been disposed." : card.Failure.Message();
            _card = null;
            card.Dispose();
        }

        if (_disposed)
        {
            _ended.TrySetResult();
        }
    }

    // Sends the scene while the processor builds its own tree. If one of the two fails, the other is stopped.
    private async ValueTask<IRayScene> PrepareAsync(ICard card, RayGeometry geometry, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<ICardScene?> sending = Task.Run(() => SendAsync(card, geometry, stop), CancellationToken.None);
        IRayScene? own = null;
        try
        {
            own = await _processor.PrepareAsync(geometry, stop.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await ((Task)sending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (sending.IsCompletedSuccessfully)
            {
                sending.Result?.Dispose();
            }

            // If the processor was stopped because sending failed, that failure is the one to report, just below.
            if (exception is not OperationCanceledException || ct.IsCancellationRequested || !sending.IsFaulted)
            {
                throw;
            }
        }

        try
        {
            ICardScene? sent = await sending.ConfigureAwait(false);
            return new VulkanRayScene(card, sent, own!, _batches, _settings, ReleaseIfPossible, Leave);
        }
        catch
        {
            if (own is not null)
            {
                await own.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }
    }

    private async Task<ICardScene?> SendAsync(ICard card, RayGeometry geometry, CancellationTokenSource stop)
    {
        try
        {
            var parts = new CardGeometry(geometry);
            if (parts.IsEmpty)
            {
                return null;
            }

            await _sending.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                return card.Send(parts, stop.Token);
            }
            finally
            {
                _sending.Release();
            }
        }
        catch
        {
            await stop.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }
}
