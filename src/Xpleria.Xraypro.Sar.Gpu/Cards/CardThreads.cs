namespace Xpleria.Xraypro.Sar.Gpu.Cards;

/// <summary>
/// The threads that work for one card, as many as it needs at once. They are not those of the pool: a driver that never
/// comes back keeps its thread for ever, and the application would miss it there.
/// </summary>
/// <remarks>
/// Whoever starts a thread is held up until it runs, which takes seconds on a busy machine. So a helper does nothing else,
/// and <see cref="Run"/> never waits. A thread that is free takes the next work itself.
/// The execution context of the caller does not go along: entering and leaving it can call code of the application, and if
/// that blocked, the thread would be missing without anybody noticing.
/// </remarks>
internal sealed class CardThreads
{
    // Not a Lock, because threads wait on it.
    private readonly object _gate = new();
    private readonly LinkedList<Work> _work = new();
    private readonly SemaphoreSlim _isNeeded = new(0);
    private readonly Action<Thread> _start;

    // Threads that wait for work, those that are being started, and all that have not ended, with the helper.
    private int _idle;
    private int _coming;
    private int _living = 1;
    private bool _isClosed;

    /// <summary>Starts the helper.</summary>
    /// <param name="start">Starts one of the other threads.</param>
    /// <exception cref="Tracing.RayTracerException">The system refuses the thread.</exception>
    public CardThreads(Action<Thread> start)
    {
        _start = start;
        StartOwn(Help, "Xraypro graphics card helper");
    }

    /// <summary>Threads that have not ended.</summary>
    public int Living
    {
        get
        {
            lock (_gate)
            {
                return _living;
            }
        }
    }

    /// <summary>Work that no thread has taken yet.</summary>
    public int Queued
    {
        get
        {
            lock (_gate)
            {
                return _work.Count;
            }
        }
    }

    /// <summary>Starts a thread for the card itself; the caller waits until it runs.</summary>
    /// <exception cref="Tracing.RayTracerException">The system refuses the thread.</exception>
    public static void StartOwn(ThreadStart work, string name, Action<Thread>? start = null)
    {
        try
        {
            var thread = new Thread(work) { IsBackground = true, Name = name };
            if (start is null)
            {
                thread.UnsafeStart();
            }
            else
            {
                start(thread);
            }
        }
        catch (Exception exception)
        {
            throw NoThreadException.Report(exception);
        }
    }

    /// <summary>Lets a thread do the work, which must not throw.</summary>
    /// <param name="work">To be handed over once.</param>
    public void Run(Work work)
    {
        lock (_gate)
        {
            // It may have been cancelled while it was being handed over. If the threads are closed, it was: see Close.
            if (_isClosed || work.IsDropped)
            {
                return;
            }

            _work.AddLast(work.Place);

            // One that was woken counts as idle until it runs, and so does the work it was woken for.
            if (_idle >= _work.Count)
            {
                Monitor.Pulse(_gate);
                return;
            }
        }

        _isNeeded.Release();
    }

    /// <summary>
    /// Takes cancelled work out of the queue, or it would keep the caller's memory until a thread is free. Does nothing if a
    /// thread has it already; if it has not been handed over yet, it never gets into the queue.
    /// </summary>
    public void Drop(Work work)
    {
        lock (_gate)
        {
            work.IsDropped = true;
            if (work.Place.List is not null)
            {
                _work.Remove(work.Place);
            }
        }
    }

    /// <summary>
    /// Ends the threads. One that hangs stays. To be called when all work has ended: what is still in the queue was cancelled,
    /// and would only keep the caller's memory.
    /// </summary>
    public void Close()
    {
        lock (_gate)
        {
            _isClosed = true;
            _work.Clear();
            Monitor.PulseAll(_gate);
        }

        _isNeeded.Release();
    }

    private void Help()
    {
        while (true)
        {
            _isNeeded.Wait();
            while (IsMissing())
            {
                try
                {
                    // Not in the lock: this may take seconds.
                    _start(new Thread(Loop) { IsBackground = true, Name = "Xraypro graphics card" });
                }
                catch (Exception exception)
                {
                    if (!Refuse(exception))
                    {
                        break;
                    }
                }
            }

            lock (_gate)
            {
                if (_isClosed)
                {
                    _living--;
                    return;
                }
            }
        }
    }

    // Counts the thread at once, so that work that comes meanwhile does not ask for it again.
    private bool IsMissing()
    {
        lock (_gate)
        {
            if (_isClosed || _work.Count <= _idle + _coming)
            {
                return false;
            }

            _coming++;
            _living++;
            return true;
        }
    }

    // False if nothing that waits may be refused. That work is left to the threads that there are.
    private bool Refuse(Exception exception)
    {
        LinkedListNode<Work>? one;
        lock (_gate)
        {
            _coming--;
            _living--;
            if (_work.Count <= _idle + _coming)
            {
                return true;
            }

            one = _work.First;
            while (one is { Value.Refuse: null })
            {
                one = one.Next;
            }

            if (one is null)
            {
                return false;
            }

            _work.Remove(one);
        }

        one.Value.Refuse!(exception);
        return true;
    }

    private void Loop()
    {
        bool isNew = true;
        while (true)
        {
            Work work;
            lock (_gate)
            {
                if (isNew)
                {
                    // In one step with taking the work, or the helper would start another thread for it.
                    _coming--;
                    isNew = false;
                }

                while (_work.Count == 0)
                {
                    if (_isClosed)
                    {
                        _living--;
                        return;
                    }

                    _idle++;
                    Monitor.Wait(_gate);
                    _idle--;
                }

                work = _work.First!.Value;
                _work.RemoveFirst();
            }

            work.Do();
        }
    }

    /// <summary>A piece of work for the threads.</summary>
    internal sealed class Work
    {
        /// <param name="work">Called once, unless the work is refused or dropped.</param>
        /// <param name="refuse">
        /// Called instead if the system refuses a thread. Without it the work waits until another thread is free.
        /// </param>
        public Work(Action work, Action<Exception>? refuse)
        {
            (Do, Refuse) = (work, refuse);

            // Here and not when it is needed: a cancellation that fails for lack of memory would leave a call that never ends.
            Place = new(this);
        }

        public Action Do { get; }

        public Action<Exception>? Refuse { get; }

        /// <summary>Its place in the queue. Used only in the lock of the threads, like the next one.</summary>
        public LinkedListNode<Work> Place { get; }

        public bool IsDropped { get; set; }
    }
}

/// <summary>The system has refused a thread. That says nothing about the card, so it is not counted against it.</summary>
internal sealed class NoThreadException(Exception cause) : Exception("The system refuses a thread.", cause)
{
    /// <summary>What an image is told.</summary>
    public static Tracing.RayTracerException Report(Exception cause) =>
        new("The system has no thread for the graphics card.", new NoThreadException(cause));
}
