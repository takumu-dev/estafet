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
    public async Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken)
    {
        while (time - Now is { Ticks: > 0 } rest)
        {
            // A timer counts only full milliseconds, and it can end a little too early.
            await Task.Delay(
                TimeSpan.FromMilliseconds(Math.Ceiling(rest.TotalMilliseconds)),
                realTime,
                cancellationToken);
        }
    }

    /// <summary>The computer keeps this clock going, so this work only waits for its end.</summary>
    /// <param name="cancellationToken">Ends the wait.</param>
    public async Task<string> RunAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, realTime, cancellationToken);
        throw new UnreachableException("A wait without a limit ended.");
    }
}
