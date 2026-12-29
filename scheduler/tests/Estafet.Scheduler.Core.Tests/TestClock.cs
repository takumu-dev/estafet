using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Plugins;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

/// <summary>A clock of the run that moves only when the test says so.</summary>
internal sealed class TestClock : IRunningClock
{
    private readonly FakeTimeProvider _time = new();
    private readonly TaskCompletionSource<ClockEnd> _end = new();
    private readonly WatchedClock _clock;

    public TestClock() => _clock = new WatchedClock(new RealClock(_time));

    public TimeSpan Now => _clock.Now;

    public bool DevicesUseIt => true;

    public bool StandsStillForWork { get; set; } = true;

    /// <summary>The number of works that a clock with stops waits for.</summary>
    public int Holds => _clock.Holds;

    public IClockHold Hold() => _clock.Hold();

    public void CountReport(int order) => _clock.CountReport(order);

    /// <summary>How long the scheduler waits for the first time of the clock.</summary>
    public TimeSpan? StartLimit { get; private set; }

    public Task<ClockEnd> RunAsync(TimeSpan? startLimit, CancellationToken cancellationToken)
    {
        StartLimit = startLimit;
        return _end.Task.WaitAsync(cancellationToken);
    }

    public void AdvanceTo(TimeSpan time) => _time.Advance(time - Now);

    /// <summary>From now on, the clock shows no more times.</summary>
    public void Stop(ClockEnd end) => _end.SetResult(end);
}
