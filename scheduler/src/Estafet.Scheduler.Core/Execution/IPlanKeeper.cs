using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Execution;

/// <summary>Follows the steps of a run, and makes a new plan when the plan is not good any more.
/// </summary>
internal interface IPlanKeeper
{
    /// <summary>False when a part did not arrive yet, or when a change is not in the plan yet. A run does
    /// not wait for a spare part that nobody released.</summary>
    bool IsComplete { get; }

    /// <summary>Says that the order for a step is on its way to the device.</summary>
    void Start(PlannedStep step, TimeSpan now);

    /// <summary>Uses a report of a step that did not end.</summary>
    void Report(PlannedStep step, OrderReport report);

    /// <summary>Uses the last report of a step that is done.</summary>
    /// <param name="step">The step.</param>
    /// <param name="report">The report.</param>
    /// <param name="time">The end of the step.</param>
    void End(PlannedStep step, OrderReport report, TimeSpan time);

    /// <summary>Brings a part that no plan has into the run.</summary>
    void Arrive(string part, TimeSpan now);

    /// <summary>Looks for late steps, new parts and parts that waited too long.</summary>
    /// <returns>When it must look again, also without a report. Null if this is not necessary.</returns>
    TimeSpan? Look(TimeSpan now);

    /// <summary>Returns false for a step that must wait for the next plan.</summary>
    bool CanStart(PlannedStep step);

    /// <summary>Returns true when the run needs a new plan now.</summary>
    bool NeedsPlan(TimeSpan now);

    /// <summary>Makes a new plan. No other function is called before its end.</summary>
    Task<PlanChange> MakePlanAsync(CancellationToken cancellationToken);
}

/// <summary>What the run does after the search for a new plan.</summary>
internal abstract record PlanChange
{
    /// <summary>The run continues with a new plan.</summary>
    /// <param name="Plan">The steps that did not start.</param>
    /// <param name="Active">The steps that a device does now, with their real vehicles.</param>
    internal sealed record Changed(Plan Plan, IReadOnlyList<PlannedStep> Active) : PlanChange;

    /// <summary>The old plan continues.</summary>
    internal sealed record Same : PlanChange;

    /// <summary>The run cannot continue.</summary>
    internal sealed record NotPossible(string Reason) : PlanChange;
}
