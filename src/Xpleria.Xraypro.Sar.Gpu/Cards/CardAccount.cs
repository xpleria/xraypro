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
/// Reads what cards of the same tracer that failed still hold. Called inside the lock of the account, so it must not wait.
/// </param>
internal sealed class CardAccount(ICard card, CardSettings settings, Func<long>? earlier = null)
{
    // Another program may give memory back without a word, so whoever waits looks again this often.
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);

    private readonly Lock _gate = new();
    private readonly LinkedList<Waiting> _queue = [];
    private long _held;
    private bool _isBuilding;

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
            Serve();
        }

        while (!answer.IsCompleted)
        {
            TimeSpan left = settings.Patience - Stopwatch.GetElapsedTime(start);
            if (left > TimeSpan.Zero && !ct.IsCancellationRequested)
            {
                // Neither end of the delay throws here.
                await Task.WhenAny(answer, Task.Delay(left < Interval ? left : Interval, ct)).ConfigureAwait(false);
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

                Serve();
            }
        }

        return await answer.ConfigureAwait(false);
    }

    // Called inside the lock, whenever something may have changed. The limit is read again every time, because other programs
    // use the card as well.
    private void Serve()
    {
        if (_queue.Count == 0)
        {
            return;
        }

        CardFailure failure = card.Failure;
        long gone = earlier?.Invoke() ?? 0;
        long limit = failure == CardFailure.None
            ? Math.Min(card.ReadLimit(gone), (settings.MaxMemoryBytes ?? long.MaxValue) - gone) - card.OwnBytes
            : 0;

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
                    failure != CardFailure.None ? failure.Message() : "The graphics card has not enough memory for the scene."));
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

                account.Serve();
            }
        }
    }
}
