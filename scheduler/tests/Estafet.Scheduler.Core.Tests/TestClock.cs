using Estafet.Scheduler.Clocks;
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

    public Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken) =>
        _clock.WaitUntilAsync(time, cancellationToken);

    public Task<string> RunAsync(CancellationToken cancellationToken) =>
        _end.Task.WaitAsync(cancellationToken);

    public void AdvanceTo(TimeSpan time) => _time.Advance(time - Now);

    /// <summary>From now on, the clock shows no more times.</summary>
    public void Stop(string reason) => _end.SetResult(reason);
}
