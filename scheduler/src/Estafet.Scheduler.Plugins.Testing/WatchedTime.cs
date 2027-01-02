using System.Diagnostics.CodeAnalysis;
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
        Wait wait = new(this, callback);
        wait.Start(base.CreateTimer(wait.End, state, Timeout.InfiniteTimeSpan, period), dueTime, period);
        return wait;
    }

    private void Add(Wait wait)
    {
        lock (_lock)
        {
            _ = _waits.Add(wait);
            _startedWaits++;
        }
    }

    private void Remove(Wait wait)
    {
        lock (_lock)
        {
            _ = _waits.Remove(wait);
        }
    }

    /// <summary>A timer of the tested code.</summary>
    private sealed class Wait(WatchedTime time, TimerCallback callback) : ITimer
    {
        private ITimer? _timer;
        private TimeSpan _period;

        public TimeSpan Length { get; private set; }

        [MemberNotNull(nameof(_timer))]
        public void Start(ITimer timer, TimeSpan dueTime, TimeSpan period)
        {
            _timer = timer;
            _ = Change(dueTime, period);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _period = period;
            time.Remove(this);
            if (dueTime != Timeout.InfiniteTimeSpan)
            {
                Length = dueTime;
                time.Add(this);
            }

            return _timer!.Change(dueTime, period);
        }

        /// <summary>The tested code continues now, so it does not wait any more.</summary>
        public void End(object? state)
        {
            if (_period == Timeout.InfiniteTimeSpan)
            {
                time.Remove(this);
            }

            callback(state);
        }

        public void Dispose()
        {
            time.Remove(this);
            _timer!.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            time.Remove(this);
            return _timer!.DisposeAsync();
        }
    }
}
