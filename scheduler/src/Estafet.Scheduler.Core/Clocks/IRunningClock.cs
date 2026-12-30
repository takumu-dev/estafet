using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Clocks;

/// <summary>
/// The clock of a run, with the work that keeps it going. The other code of the scheduler and the
/// plugins see only <see cref="IRunClock"/>, and they do not know which clock is active.
/// </summary>
public interface IRunningClock : IRunClock
{
    /// <summary>
    /// The devices use this clock too, so the times in their reports are times of the run. If not,
    /// these times come from other clocks, and the scheduler uses the time when it got the report.
    /// </summary>
    bool DevicesUseIt { get; }

    /// <summary>The clock stands still while a program has work, so a run always gives the same result.
    /// If not, the devices continue during the work.</summary>
    bool StandsStillForWork { get; }

    /// <summary>
    /// Says that the scheduler got a report of an order. A clock that stands still for work also
    /// stands still for a report that is on its way, so it must know which reports arrived.
    /// </summary>
    /// <param name="order">The number of the order.</param>
    void CountReport(int order);

    /// <summary>Keeps the clock going.</summary>
    /// <param name="startLimit">How long the first time can need, on the clock of the computer. Without
    /// it, the clock waits without a limit.</param>
    /// <param name="cancellationToken">Ends the work with an
    /// <see cref="OperationCanceledException"/>.</param>
    /// <returns>Why the clock can show no more times.</returns>
    Task<ClockEnd> RunAsync(TimeSpan? startLimit, CancellationToken cancellationToken);
}
