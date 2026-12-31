namespace FallingSand.Fast;

/// <summary>
/// Runs very short parallel phases on dedicated threads. Workers spin for a moment after each phase,
/// because the next one usually follows within microseconds, and then go to sleep.
/// </summary>
internal sealed class WorkerPool : IDisposable
{
    private const int SpinsBeforeSleep = 2000;

    private sealed class Phase(Action<int> body, int count)
    {
        private int _next = -1;
        private int _completed;

        public bool IsComplete => Volatile.Read(ref _completed) == count;

        /// <summary>Takes items until none are left. The shared counter evens out fast and slow cores.</summary>
        public void Work()
        {
            int item;
            while ((item = Interlocked.Increment(ref _next)) < count)
            {
                body(item);
                Interlocked.Increment(ref _completed);
            }
        }
    }

    private readonly Thread[] _threads;
    private readonly SemaphoreSlim _wake = new(0);
    private Phase? _current;
    private int _sleepers;
    private volatile bool _stopping;

    public WorkerPool(int threadCount)
    {
        // The calling thread takes part as well.
        _threads = new Thread[threadCount - 1];
        for (int i = 0; i < _threads.Length; i++)
        {
            _threads[i] = new Thread(WorkerLoop) { IsBackground = true, Name = $"Sand worker {i + 1}" };
            _threads[i].Start();
        }
    }

    /// <summary>Calls <paramref name="body"/> for 0..count-1 and returns when all calls have finished.</summary>
    public void Run(int count, Action<int> body)
    {
        if (count == 1 || _threads.Length == 0)
        {
            for (int i = 0; i < count; i++) body(i);
            return;
        }

        var phase = new Phase(body, count);
        Interlocked.Exchange(ref _current, phase);
        WakeSleepers();
        phase.Work();

        var spinner = new SpinWait();
        while (!phase.IsComplete) spinner.SpinOnce(sleep1Threshold: -1);
    }

    private void WorkerLoop()
    {
        Phase? last = null;
        while (!_stopping)
        {
            Phase? phase = WaitForNext(last);
            if (phase is null) continue;
            phase.Work();
            last = phase;
        }
    }

    private Phase? WaitForNext(Phase? last)
    {
        for (int i = 0; i < SpinsBeforeSleep; i++)
        {
            Phase? phase = Volatile.Read(ref _current);
            if (phase != last) return phase;
            Thread.SpinWait(8);
        }

        // Announce the sleep first and then look again, so that a phase published in between is not
        // missed. An unneeded wake-up is harmless.
        Interlocked.Increment(ref _sleepers);
        if (Volatile.Read(ref _current) == last && !_stopping) _wake.Wait();
        return null;
    }

    private void WakeSleepers()
    {
        int sleepers = Interlocked.Exchange(ref _sleepers, 0);
        if (sleepers > 0) _wake.Release(sleepers);
    }

    public void Dispose()
    {
        _stopping = true;
        if (_threads.Length > 0) _wake.Release(_threads.Length);
        foreach (Thread thread in _threads) thread.Join();
        _wake.Dispose();
    }
}
