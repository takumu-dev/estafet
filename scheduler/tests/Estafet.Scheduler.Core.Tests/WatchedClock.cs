using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Tests;

/// <summary>Counts what the executor tells its clock.</summary>
internal sealed class WatchedClock(IRunClock clock, bool devicesUseIt = true) : IRunningClock
{
    private readonly Lock _lock = new();

    public TimeSpan Now => clock.Now;

    public bool DevicesUseIt => devicesUseIt;

    public int Holds { get; private set; }

    /// <summary>How many times the last hold ended.</summary>
    public int TimesFree { get; private set; }

    public List<int> Reports { get; } = [];

    public IClockHold Hold()
    {
        lock (_lock)
        {
            Holds++;
        }

        return new WatchedHold(this, clock.Hold());
    }

    public void CountReport(int order) => Reports.Add(order);

    public Task<string> RunAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    private void Free()
    {
        lock (_lock)
        {
            Holds--;
            TimesFree += Holds == 0 ? 1 : 0;
        }
    }

    private sealed class WatchedHold(WatchedClock clock, IClockHold hold) : IClockHold
    {
        private bool _isFree;

        public Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken) =>
            hold.WaitUntilAsync(time, cancellationToken);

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
