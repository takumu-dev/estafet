using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Tests;

/// <summary>
/// A clock that stands still while a program has work, and then jumps to the next time for which
/// somebody waits. It wakes only one wait at a time, so the same run always has the same sequence.
/// </summary>
internal sealed class EventClock : IRunningClock
{
    private readonly Lock _lock = new();
    private readonly PriorityQueue<TaskCompletionSource, (TimeSpan Time, int Number)> _waits = new();
    private int _holds;
    private int _number;

    public TimeSpan Now { get; private set; }

    public bool DevicesUseIt => true;

    public bool StandsStillForWork => true;

    public IClockHold Hold()
    {
        lock (_lock)
        {
            _holds++;
        }

        return new Work(this);
    }

    public void CountReport(int order)
    {
        // No device waits for this.
    }

    public Task<ClockEnd> RunAsync(TimeSpan? startLimit, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    private Task WaitAsync(TimeSpan time, CancellationToken cancellationToken)
    {
        TaskCompletionSource wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (time <= Now)
            {
                return Task.CompletedTask;
            }

            _waits.Enqueue(wait, (time, _number++));
        }

        _ = cancellationToken.Register(() => End(wait, wait => wait.TrySetCanceled(cancellationToken)));
        Free();
        return wait.Task;
    }

    /// <summary>Ends a wait. Its owner holds the clock again.</summary>
    private void End(TaskCompletionSource wait, Func<TaskCompletionSource, bool> end)
    {
        lock (_lock)
        {
            _holds += end(wait) ? 1 : 0;
        }
    }

    private void Free()
    {
        lock (_lock)
        {
            _holds--;
            while (_holds == 0 && _waits.TryDequeue(out TaskCompletionSource? next, out (TimeSpan Time, int Number) entry))
            {
                if (!next.Task.IsCompleted)
                {
                    Now = entry.Time;
                    End(next, wait => wait.TrySetResult());
                }
            }
        }
    }

    private sealed class Work(EventClock clock) : IClockHold
    {
        private bool _isFree;

        public Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken) =>
            clock.WaitAsync(time, cancellationToken);

        public void Dispose()
        {
            if (!_isFree)
            {
                _isFree = true;
                clock.Free();
            }
        }
    }
}
