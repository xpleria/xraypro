using System.Diagnostics;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>
/// The memory of one card, shared by all scenes of a tracer. Without it, several images that look at the same moment would
/// see the same free memory and together take too much. It also sees to it that one scene at a time is sent and built,
/// because building needs far more memory than what stays.
/// </summary>
/// <param name="card">The card.</param>
/// <param name="settings">The settings of the tracer.</param>
/// <param name="earlier">
/// Reads what cards of the same tracer that failed still hold. It must not wait.
/// </param>
internal sealed class CardAccount(WatchedCard card, CardSettings settings, Func<long>? earlier = null)
{
    private readonly Lock _gate = new();
    private readonly LinkedList<Waiting> _queue = [];
    private long _held;
    private bool _isBuilding;

    // Whether the limit is being read, and whether something has changed since that began.
    private bool _isReading;
    private bool _hasChanged;

    private sealed record Waiting(CardNeed Need)
    {
        public TaskCompletionSource<Reservation> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Memory that is reserved now.</summary>
    public long Held
    {
        get
        {
            lock (_gate)
            {
                return _held;
            }
        }
    }

    /// <summary>
    /// Waits in the order of arrival until the scene has its memory and it is its turn to be sent. Every call ends within
    /// the time limit.
    /// </summary>
    /// <exception cref="RayTracerException">The scene is too large, the wait took too long, or the card failed.</exception>
    public async Task<Reservation> ReserveAsync(CardNeed need, CancellationToken ct)
    {
        long start = Stopwatch.GetTimestamp();
        var own = new Waiting(need);
        Task<Reservation> answer = own.Answer.Task;
        lock (_gate)
        {
            _queue.AddLast(own);
        }

        Look();

        while (!answer.IsCompleted)
        {
            TimeSpan left = settings.Patience - Stopwatch.GetElapsedTime(start);
            if (left > TimeSpan.Zero && !ct.IsCancellationRequested)
            {
                // Neither end of the delay throws here.
                await Task.WhenAny(answer, Task.Delay(left < settings.MemoryInterval ? left : settings.MemoryInterval, ct)).ConfigureAwait(false);
            }

            lock (_gate)
            {
                bool givesUp = ct.IsCancellationRequested || Stopwatch.GetElapsedTime(start) >= settings.Patience;
                if (givesUp && _queue.Remove(own))
                {
                    own.Answer.SetException(ct.IsCancellationRequested
                        ? new OperationCanceledException(ct)
                        : new RayTracerException("The graphics card had no room for the scene in time."));
                }
            }

            Look();
        }

        Reservation place = await answer.ConfigureAwait(false);
        if (ct.IsCancellationRequested)
        {
            // Granted after the cancellation, before this one noticed it.
            place.Dispose();
            ct.ThrowIfCancellationRequested();
        }

        return place;
    }

    // Called outside the lock, whenever something may have changed.
    private void Look()
    {
        lock (_gate)
        {
            _hasChanged = true;
            if (_isReading || _queue.Count == 0)
            {
                return;
            }

            _isReading = true;
        }

        _ = ServeAsync();
    }

    // The limit is read again every time, because other programs use the card as well. Nobody holds the lock meanwhile: the
    // driver may hang.
    private async Task ServeAsync()
    {
        int stale = 0;
        while (true)
        {
            lock (_gate)
            {
                if (!_hasChanged || _queue.Count == 0)
                {
                    _isReading = false;
                    return;
                }

                _hasChanged = false;
            }

            long limit = 0;
            string refusal = "The graphics card has not enough memory for the scene.";
            if (card.Failure == CardFailure.None)
            {
                long gone = earlier?.Invoke() ?? 0;
                try
                {
                    long free = await card.ReadLimitAsync(gone).ConfigureAwait(false);
                    limit = Math.Min(free, (settings.MaxMemoryBytes ?? long.MaxValue) - gone) - card.OwnBytes;
                }
                catch (RayTracerException exception) when (exception.InnerException is NoThreadException)
                {
                    refusal = exception.Message;
                }
                catch (Exception)
                {
                    // Without a limit there is no room. If the card failed, everybody is told so.
                }
            }

            lock (_gate)
            {
                // The figure may be from before a change. That one is waiting to be looked at, so read it again.
                if (!_hasChanged || card.Failure != CardFailure.None || ++stale >= 3)
                {
                    stale = 0;
                    Serve(limit, refusal);
                }
            }
        }
    }

    private void Serve(long limit, string refusal)
    {
        CardFailure failure = card.Failure;

        // Nobody is overtaken, or a large scene would wait as long as small ones keep coming. But one that can never fit is
        // told so at once, wherever it stands.
        bool isBlocked = false;
        for (LinkedListNode<Waiting>? node = _queue.First, next; node is not null; node = next)
        {
            next = node.Next;
            Waiting one = node.Value;
            if (failure != CardFailure.None || one.Need.Greatest > limit)
            {
                _queue.Remove(node);
                one.Answer.SetException(new RayTracerException(
                    failure != CardFailure.None ? failure.Message() : refusal));
            }
            else if (!isBlocked && !_isBuilding && _held + one.Need.Greatest <= limit)
            {
                _queue.Remove(node);
                _isBuilding = true;
                _held += one.Need.Greatest;
                one.Answer.SetResult(new Reservation(this, one.Need.Greatest));
            }
            else
            {
                isBlocked = true;
            }
        }
    }

    /// <summary>The memory of one scene. Disposing it gives everything back.</summary>
    internal sealed class Reservation(CardAccount account, long bytes) : IDisposable
    {
        private long _bytes = bytes;
        private bool _isBuilding = true;

        /// <summary>Says that the scene has been built and how much memory stays with it. The next one gets its turn.</summary>
        public void Keep(long bytes) => Change(bytes);

        public void Dispose() => Change(0);

        private void Change(long bytes)
        {
            lock (account._gate)
            {
                account._held += bytes - _bytes;
                _bytes = bytes;
                if (_isBuilding)
                {
                    _isBuilding = account._isBuilding = false;
                }
            }

            account.Look();
        }
    }
}
