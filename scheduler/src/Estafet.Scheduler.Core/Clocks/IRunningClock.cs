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

    /// <summary>Keeps the clock going.</summary>
    /// <param name="cancellationToken">Ends the work with an
    /// <see cref="OperationCanceledException"/>.</param>
    /// <returns>Why the clock can show no more times. The run then ends with this error.</returns>
    Task<string> RunAsync(CancellationToken cancellationToken);
}
