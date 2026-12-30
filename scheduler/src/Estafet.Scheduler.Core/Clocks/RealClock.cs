using System.Diagnostics;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Clocks;

/// <summary>
/// The clock of the computer. It shows zero when it is made. A change of the date or the time of the
/// computer does not move it.
/// </summary>
/// <param name="realTime">The time of the computer.</param>
public sealed class RealClock(TimeProvider realTime) : IRunningClock
{
    private readonly long _start = realTime.GetTimestamp();

    /// <summary>This clock needs no other program and has no settings.</summary>
    public static ClockOption Option { get; } = new(
        "real", (_, realTime) => new Checked<IRunningClock>.Valid(new RealClock(realTime)));

    /// <inheritdoc/>
    public TimeSpan Now => realTime.GetElapsedTime(_start);

    /// <summary>The scheduler makes this clock, and no device can read it.</summary>
    public bool DevicesUseIt => false;

    /// <inheritdoc/>
    public bool StandsStillForWork => false;

    /// <summary>Nobody can stop this clock, so a hold changes nothing.</summary>
    public IClockHold Hold() => new Work(this, realTime);

    /// <summary>This clock does not wait for the reports.</summary>
    /// <param name="order">The number of the order.</param>
    public void CountReport(int order)
    {
    }

    /// <summary>The computer keeps this clock going, so this work only waits for its end.</summary>
    /// <param name="startLimit">Has no effect, because this clock shows a time immediately.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    public async Task<ClockEnd> RunAsync(TimeSpan? startLimit, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, realTime, cancellationToken);
        throw new UnreachableException("A wait without a limit ended.");
    }

    private sealed class Work(RealClock clock, TimeProvider realTime) : IClockHold
    {
        public async Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken)
        {
            while (time - clock.Now is { Ticks: > 0 } rest)
            {
                // A timer counts only full milliseconds, and it can end a little too early.
                await Task.Delay(
                    TimeSpan.FromMilliseconds(Math.Ceiling(rest.TotalMilliseconds)),
                    realTime,
                    cancellationToken);
            }
        }

        public void Dispose()
        {
            // The clock did not stop.
        }
    }
}
