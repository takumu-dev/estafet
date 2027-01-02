using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Plugins.Testing;

/// <summary>
/// The time of the computer in a test. It moves only when the test says so, and it knows for how long
/// the tested code waits. With this, a test can move the time at the correct moment, also on a slow
/// computer.
/// </summary>
internal sealed class WatchedTime : FakeTimeProvider
{
    private readonly Lock _lock = new();
    private readonly HashSet<Wait> _waits = [];
    private int _startedWaits;

    /// <summary>The length of the shortest wait that is active now, or null without a wait. It does not
    /// become smaller while the wait continues.</summary>
    public TimeSpan? ShortestWait
    {
        get
        {
            lock (_lock)
            {
                return _waits.Count == 0 ? null : _waits.Min(wait => wait.Length);
            }
        }
    }

    /// <summary>How many waits started until now.</summary>
    public int StartedWaits
    {
        get
        {
            lock (_lock)
            {
                return _startedWaits;
            }
        }
    }

    /// <inheritdoc/>
    public override ITimer CreateTimer(
        TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Wait wait = new(
            this,
            callback,
            end => base.CreateTimer(
                end, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan));
        _ = wait.Change(dueTime, period);
        return wait;
    }

    /// <summary>A timer of the tested code.</summary>
    private sealed class Wait : ITimer
    {
        private readonly WatchedTime _time;
        private readonly TimerCallback _callback;
        private readonly ITimer _timer;
        private TimeSpan _period;
        private bool _isOver;

        public Wait(
            WatchedTime time, TimerCallback callback, Func<TimerCallback, ITimer> createTimer)
        {
            _time = time;
            _callback = callback;
            _timer = createTimer(End);
        }

        public TimeSpan Length { get; private set; }

        /// <summary>The wait is visible only after the timer started. The test could otherwise move the
        /// time before the timer counts it.</summary>
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (_time._lock)
            {
                _ = _time._waits.Remove(this);
                _period = period;
                _isOver = false;
                Length = dueTime;
            }

            bool isChanged = _timer.Change(dueTime, period);
            lock (_time._lock)
            {
                if (dueTime != Timeout.InfiniteTimeSpan)
                {
                    _time._startedWaits++;
                    // With a length of zero, the timer can be over now.
                    _ = !_isOver && _time._waits.Add(this);
                }
            }

            return isChanged;
        }

        public void Dispose()
        {
            Remove();
            _timer.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            Remove();
            return _timer.DisposeAsync();
        }

        /// <summary>The tested code continues now, so it does not wait any more. A repeated timer starts
        /// its next wait.</summary>
        private void End(object? state)
        {
            lock (_time._lock)
            {
                if (_period == Timeout.InfiniteTimeSpan)
                {
                    _isOver = true;
                    _ = _time._waits.Remove(this);
                }
                else
                {
                    Length = _period;
                }
            }

            _callback(state);
        }

        private void Remove()
        {
            lock (_time._lock)
            {
                _isOver = true;
                _ = _time._waits.Remove(this);
            }
        }
    }
}
