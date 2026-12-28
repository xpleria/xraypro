namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>
/// The threads that work for one card, as many as it needs at once. They are not those of the pool: a driver that never
/// comes back keeps its thread for ever, and the application would miss it there.
/// </summary>
internal sealed class CardThreads
{
    // Not a Lock, because threads wait on it.
    private readonly object _gate = new();
    private readonly Queue<Action> _work = new();
    private int _idle;
    private bool _isClosed;

    /// <summary>Lets a thread do the work, which must not throw.</summary>
    public void Run(Action work)
    {
        // Whatever the application keeps for a call goes along, as with the pool.
        var context = ExecutionContext.Capture();
        lock (_gate)
        {
            _work.Enqueue(context is null ? work : () => ExecutionContext.Run(context, _ => work(), null));

            // One that was woken counts as idle until it runs, and so does the work it was woken for.
            if (_idle >= _work.Count)
            {
                Monitor.Pulse(_gate);
                return;
            }
        }

        new Thread(Loop) { IsBackground = true, Name = "Xraypro graphics card" }.UnsafeStart();
    }

    /// <summary>Ends the threads when they have nothing to do. One that hangs stays.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _isClosed = true;
            Monitor.PulseAll(_gate);
        }
    }

    private void Loop()
    {
        while (true)
        {
            Action work;
            lock (_gate)
            {
                while (_work.Count == 0)
                {
                    if (_isClosed)
                    {
                        return;
                    }

                    _idle++;
                    Monitor.Wait(_gate);
                    _idle--;
                }

                work = _work.Dequeue();
            }

            work();
        }
    }
}
