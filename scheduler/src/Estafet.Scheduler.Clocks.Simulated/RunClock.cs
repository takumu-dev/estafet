using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Clocks.Simulated;

/// <summary>
/// A clock that somebody else moves with <see cref="AdvanceTo"/>. It knows if the scheduler has more
/// work for the present time.
/// </summary>
/// <param name="realTime">The time of the computer.</param>
internal sealed class RunClock(TimeProvider realTime) : IRunClock
{
    /// <summary>A report that needs more real time is lost, for example with its connection.</summary>
    private static readonly TimeSpan _reportLimit = TimeSpan.FromSeconds(5);
    private readonly Lock _lock = new();
    private readonly PriorityQueue<Waiter, TimeSpan> _waiting = new();
    private readonly Dictionary<int, int> _reports = [];
    private TaskCompletionSource _changed = NewSignal();
    private TimeSpan _now;
    private int _holds;
    private bool _worked;

    public TimeSpan Now
    {
        get
        {
            lock (_lock)
            {
                return _now;
            }
        }
    }

    public IClockHold Hold() => new Work(this);

    /// <summary>Moves the clock, and wakes all who wait for this time. It never goes back.</summary>
    public void AdvanceTo(TimeSpan time)
    {
        lock (_lock)
        {
            _now = time > _now ? time : _now;
            while (_waiting.TryPeek(out Waiter? waiter, out TimeSpan end) && end <= _now)
            {
                _ = _waiting.Dequeue();
                waiter.Wake();
            }
        }
    }

    /// <summary>Counts a report of an order that the scheduler got.</summary>
    public void CountReport(int order)
    {
        lock (_lock)
        {
            _reports[order] = _reports.GetValueOrDefault(order) + 1;
            Signal();
        }
    }

    /// <summary>
    /// Waits until the scheduler has all these reports, and until no work holds the clock. It does not
    /// wait for a lost report without an end.
    /// </summary>
    /// <param name="reports">The orders, and how many reports the device sent for each one.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>True if there was work since the last call.</returns>
    public async Task<bool> WaitUntilIdleAsync(
        IReadOnlyCollection<KeyValuePair<int, int>> reports, CancellationToken cancellationToken)
    {
        await WaitForReportsAsync(reports, cancellationToken);
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                if (_holds == 0)
                {
                    bool worked = _worked;
                    _worked = false;
                    return worked;
                }

                changed = _changed.Task;
            }

            await changed.WaitAsync(cancellationToken);
        }
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task WaitForReportsAsync(
        IReadOnlyCollection<KeyValuePair<int, int>> reports, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = new(_reportLimit, realTime);
        using var either =
            CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                if (reports.All(sent => _reports.GetValueOrDefault(sent.Key) >= sent.Value))
                {
                    return;
                }

                changed = _changed.Task;
            }

            try
            {
                await changed.WaitAsync(either.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>Wakes the waits for a change. The caller has the lock.</summary>
    private void Signal()
    {
        _changed.SetResult();
        _changed = NewSignal();
    }

    private void StartWork()
    {
        lock (_lock)
        {
            _holds++;
            _worked = true;
        }
    }

    private void EndWork()
    {
        lock (_lock)
        {
            _holds--;
            Signal();
        }
    }

    private sealed class Work : IClockHold
    {
        private readonly RunClock _clock;
        private bool _holds;

        public Work(RunClock clock)
        {
            _clock = clock;
            Take();
        }

        public async Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Waiter waiter = new(Take);
            lock (_clock._lock)
            {
                if (time <= _clock._now)
                {
                    return;
                }

                _clock._waiting.Enqueue(waiter, time);
                Dispose();
            }

            await using CancellationTokenRegistration onCancel =
                cancellationToken.Register(() => waiter.Cancel(cancellationToken));
            await waiter.Task;
        }

        public void Dispose()
        {
            lock (_clock._lock)
            {
                if (_holds)
                {
                    _holds = false;
                    _clock.EndWork();
                }
            }
        }

        private void Take()
        {
            lock (_clock._lock)
            {
                _holds = true;
                _clock.StartWork();
            }
        }
    }

    /// <summary>One wait. The work holds the clock again before the wait ends, so that nobody sees an
    /// idle clock between the two.</summary>
    private sealed class Waiter(Action takeHold)
    {
        private readonly TaskCompletionSource _end = NewSignal();
        private int _isOver;

        public Task Task => _end.Task;

        public void Wake()
        {
            if (Interlocked.Exchange(ref _isOver, 1) == 0)
            {
                takeHold();
                _end.SetResult();
            }
        }

        public void Cancel(CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _isOver, 1) == 0)
            {
                takeHold();
                _end.SetCanceled(cancellationToken);
            }
        }
    }
}
