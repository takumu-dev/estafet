using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Tests;

/// <summary>Counts what the executor tells its clock.</summary>
internal sealed class WatchedClock(IRunClock clock, bool devicesUseIt = true) : IRunningClock
{
    private readonly Lock _lock = new();

    /// <summary>The times that somebody waits for.</summary>
    private readonly List<TimeSpan> _waits = [];
    private int _holds;

    public TimeSpan Now => clock.Now;

    public bool DevicesUseIt => devicesUseIt;

    public bool StandsStillForWork => true;

    /// <summary>The number of works that hold the clock now. A wait counts from the moment when the clock
    /// shows its time, because a busy computer can continue the work much later.</summary>
    public int Holds
    {
        get
        {
            lock (_lock)
            {
                return _holds + _waits.Count(time => time <= Now);
            }
        }
    }

    /// <summary>How many times the last hold ended.</summary>
    public int TimesFree { get; private set; }

    public List<int> Reports { get; } = [];

    public IClockHold Hold()
    {
        Take();
        return new WatchedHold(this, clock.Hold());
    }

    public void CountReport(int order) => Reports.Add(order);

    public Task<ClockEnd> RunAsync(TimeSpan? startLimit, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    private void Take()
    {
        lock (_lock)
        {
            _holds++;
        }
    }

    private void Free()
    {
        lock (_lock)
        {
            _holds--;
            TimesFree += _holds == 0 ? 1 : 0;
        }
    }

    private void StartWait(TimeSpan time)
    {
        lock (_lock)
        {
            _waits.Add(time);
            Free();
        }
    }

    private void EndWait(TimeSpan time)
    {
        lock (_lock)
        {
            _ = _waits.Remove(time);
            Take();
        }
    }

    private sealed class WatchedHold(WatchedClock clock, IClockHold hold) : IClockHold
    {
        private bool _isFree;

        /// <summary>The clock continues during the wait.</summary>
        public async Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken)
        {
            if (time <= clock.Now)
            {
                return;
            }

            // The inner clock must know the wait before this clock is free, or it can move too early.
            Task wait = hold.WaitUntilAsync(time, cancellationToken);
            clock.StartWait(time);
            try
            {
                await wait;
            }
            finally
            {
                clock.EndWait(time);
            }
        }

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
