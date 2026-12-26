using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Plugins;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

/// <summary>A clock of the run that moves only when the test says so.</summary>
internal sealed class TestClock : IRunningClock
{
    private readonly FakeTimeProvider _time = new();
    private readonly TaskCompletionSource<string> _end = new();
    private readonly RealClock _clock;

    public TestClock() => _clock = new RealClock(_time);

    public TimeSpan Now => _clock.Now;

    public bool DevicesUseIt => true;

    public IClockHold Hold() => _clock.Hold();

    public void CountReport(int order) => _clock.CountReport(order);

    public Task<string> RunAsync(CancellationToken cancellationToken) =>
        _end.Task.WaitAsync(cancellationToken);

    public void AdvanceTo(TimeSpan time) => _time.Advance(time - Now);

    /// <summary>From now on, the clock shows no more times.</summary>
    public void Stop(string reason) => _end.SetResult(reason);
}
