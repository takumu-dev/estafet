namespace Estafet.Scheduler.Runs;

/// <summary>The time of the run. The logic waits on this clock, not on the computer clock.</summary>
internal interface IRunClock
{
    /// <summary>The time since the start of the clock.</summary>
    TimeSpan Now { get; }

    /// <summary>Waits until the clock shows this time or a later one.</summary>
    Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken);
}

/// <summary>A clock that somebody else moves with <see cref="AdvanceTo"/>.</summary>
internal sealed class RunClock : IRunClock
{
    private readonly Lock _lock = new();
    private readonly PriorityQueue<TaskCompletionSource, TimeSpan> _waiting = new();
    private TimeSpan _now;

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

    /// <summary>Moves the clock, and wakes all who wait for this time. It never goes back.</summary>
    public void AdvanceTo(TimeSpan time)
    {
        lock (_lock)
        {
            _now = time > _now ? time : _now;
            while (_waiting.TryPeek(out TaskCompletionSource? waiter, out TimeSpan end)
                && end <= _now)
            {
                _ = _waiting.Dequeue();
                waiter.SetResult();
            }
        }
    }

    public Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (time <= _now)
            {
                return Task.CompletedTask;
            }

            TaskCompletionSource waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiting.Enqueue(waiter, time);
            return waiter.Task.WaitAsync(cancellationToken);
        }
    }
}
