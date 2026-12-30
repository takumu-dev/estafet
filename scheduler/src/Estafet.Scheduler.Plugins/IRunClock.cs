namespace Estafet.Scheduler.Plugins;

/// <summary>The time of the run. The logic waits on this clock, not on the computer clock.</summary>
public interface IRunClock
{
    /// <summary>The time since the start of the clock.</summary>
    TimeSpan Now { get; }

    /// <summary>
    /// Starts work that depends on the time, and asks the clock to stand still during this work. A
    /// clock that can do this gives the same times in each run, also on a slow computer. A clock that
    /// cannot do it, for example the clock of the computer, goes on.
    /// </summary>
    /// <returns>The work. The disposal ends it, and the clock can go on.</returns>
    IClockHold Hold();
}

/// <summary>
/// Work that holds a clock. Hold the clock while you ask a device or use an answer, and not while you
/// wait for a device that does its order: the clock must move during that time.
/// </summary>
public interface IClockHold : IDisposable
{
    /// <summary>
    /// Waits until the clock shows this time or a later one. The clock can go on during the wait, and
    /// this work holds it again when the wait ends.
    /// </summary>
    /// <param name="time">The time since the start of the clock.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken);
}
