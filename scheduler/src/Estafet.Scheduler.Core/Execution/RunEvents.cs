using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Execution;

/// <summary>Something that happened in a run, with the time on the clock of the run.</summary>
internal abstract record RunEvent(TimeSpan Time);

/// <summary>A device answered for the first time.</summary>
internal sealed record DeviceReady(TimeSpan Time, string Device) : RunEvent(Time);

/// <summary>A device did not answer for some time. Its address can be incorrect.</summary>
internal sealed record DeviceSilent(TimeSpan Time, string Device, string Address) : RunEvent(Time);

/// <summary>There is a new plan.</summary>
/// <param name="Time">The time.</param>
/// <param name="Plan">The plan.</param>
/// <param name="Quality">How good the plan is.</param>
/// <param name="SimpleRule">How good the plan of the simple rule is, or null for a new plan during the run.
/// No device does it.</param>
/// <param name="Error">What was wrong in another plan that the planner made and does not use, or null
/// without an error.</param>
/// <param name="StoppedByTime">The computer was too slow for the full search, so the same run can get a
/// different plan the next time.</param>
internal sealed record PlanMade(
    TimeSpan Time,
    Plan Plan,
    PlanQuality Quality,
    PlanQuality? SimpleRule,
    string? Error = null,
    bool StoppedByTime = false)
    : RunEvent(Time);

/// <summary>A part arrived during the run.</summary>
internal sealed record PartArrived(TimeSpan Time, string Part) : RunEvent(Time);

/// <summary>A part is not good, so it goes to the reject place.</summary>
internal sealed record PartRejected(TimeSpan Time, string Part, string Reason) : RunEvent(Time);

/// <summary>The planner did not have a new plan in time, or it found none. The old plan continues.
/// </summary>
internal sealed record PlanMissed(TimeSpan Time, string Reason) : RunEvent(Time);

/// <summary>All devices are ready, and the first plan exists.</summary>
internal sealed record RunStarted(TimeSpan Time) : RunEvent(Time);

/// <summary>The scheduler sent the order for a step.</summary>
internal sealed record StepStarted(TimeSpan Time, int Order, PlannedStep Step) : RunEvent(Time);

/// <summary>A device reported a new state of an order.</summary>
internal sealed record OrderReported(
    TimeSpan Time, int Order, PlannedStep Step, OrderReport Report) : RunEvent(Time);

/// <summary>The order for a step is done or failed.</summary>
internal sealed record StepEnded(
    TimeSpan Time, int Order, PlannedStep Step, OrderReport Report) : RunEvent(Time);

/// <summary>There are no more steps, and no order is open.</summary>
internal sealed record RunEnded(TimeSpan Time, RunOutcome Outcome) : RunEvent(Time);

/// <summary>How a run ended.</summary>
internal abstract record RunOutcome
{
    internal sealed record Done : RunOutcome;

    /// <summary>Somebody stopped the scheduler before the run was complete.</summary>
    internal sealed record Stopped : RunOutcome;

    /// <summary>A device or a program had a problem.</summary>
    internal sealed record Failed(string? Device, string Reason) : RunOutcome;
}

/// <summary>Uses the events of a run, for example to save them.</summary>
internal interface IRunObserver
{
    void Observe(RunEvent runEvent);
}

/// <summary>Gives each event to all observers, one event at a time and in the same sequence.</summary>
internal sealed class RunEventPublisher(IEnumerable<IRunObserver> observers)
{
    private readonly IReadOnlyList<IRunObserver> _observers = [.. observers];
    private readonly Lock _lock = new();

    public void Publish(RunEvent runEvent)
    {
        lock (_lock)
        {
            foreach (IRunObserver observer in _observers)
            {
                observer.Observe(runEvent);
            }
        }
    }
}
