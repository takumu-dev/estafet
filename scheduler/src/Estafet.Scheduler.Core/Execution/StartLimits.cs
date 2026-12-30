namespace Estafet.Scheduler.Execution;

/// <summary>How long a run can wait at its start, on the clock of the computer.</summary>
/// <param name="Clock">For the first time of the clock.</param>
/// <param name="Devices">For the answers of all devices, from the first time of the clock.</param>
internal sealed record StartLimits(TimeSpan? Clock, TimeSpan? Devices)
{
    /// <summary>A person can see the warning and correct the problem, so the run waits.</summary>
    public static StartLimits None { get; } = new(null, null);

    /// <summary>Nobody looks at an automatic run, so it must end. The clock can depend on a program
    /// that needs more than a minute to start.</summary>
    public static StartLimits AutomaticRun { get; } =
        new(TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1));
}
