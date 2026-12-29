using System.Runtime.ExceptionServices;

namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>The end of something that images wait for: the start of a new card, or the last call on one that failed.</summary>
/// <remarks>
/// The end is noted before anybody is told. Telling can fail if the system has no thread at that moment, and then .NET leaves
/// out all who come later in its list. So whoever waits also looks at regular intervals. It must do so again and again: the
/// timer needs a thread too.
/// </remarks>
internal sealed class Ending(CardSettings settings)
{
    private readonly TaskCompletionSource _told = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Exception? _failure;
    private ExceptionDispatchInfo? _captured;
    private volatile bool _hasEnded;

    public bool HasEnded => _hasEnded;

    /// <summary>Notes the end; does not throw. To be called once, and <see cref="Tell"/> after it.</summary>
    /// <param name="failure">What those who wait are told, or null.</param>
    public void Note(Exception? failure = null)
    {
        _failure = failure;
        try
        {
            // Once for all, so that nobody gets the trace of another image.
            _captured = failure is null ? null : ExceptionDispatchInfo.Capture(failure);
        }
        catch (OutOfMemoryException)
        {
            // Then they get the failure without that.
        }

        _hasEnded = true;
    }

    /// <summary>
    /// Tells those who wait; does not throw. Not to be called inside a lock: the pool may have to start a thread for it, and
    /// that holds up the caller.
    /// </summary>
    public void Tell()
    {
        try
        {
            settings.Tell(_told);
        }
        catch (Exception)
        {
            // No thread to tell them. They look for themselves.
        }
    }

    /// <summary>Waits for the end, and throws what was given there.</summary>
    /// <exception cref="OperationCanceledException">Cancelled, also if the end came at the same time.</exception>
    public async Task WaitAsync(CancellationToken ct)
    {
        while (true)
        {
            // In this order: whoever was cancelled before the end must not get its failure.
            bool hasEnded = _hasEnded;
            ct.ThrowIfCancellationRequested();
            if (hasEnded)
            {
                break;
            }

            await _told.Task.WaitAsync(settings.LookInterval, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        _captured?.Throw();
        if (_failure is not null)
        {
            ExceptionDispatchInfo.Throw(_failure);
        }
    }
}
