using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Tests;

/// <summary>Changes the plan only when the test says so.</summary>
internal sealed class FakePlanKeeper : IPlanKeeper
{
    private readonly List<PlannedStep> _active = [];

    /// <summary>The result of the next search. Without one, the plan stays the same.</summary>
    public Func<PlanChange>? Next { get; set; }

    /// <summary>The steps that a device does now.</summary>
    public IReadOnlyList<PlannedStep> Active => _active;

    /// <summary>The parts whose steps must wait for the next plan.</summary>
    public HashSet<string> WaitingParts { get; } = [];

    /// <summary>All reports that are not the last one of their step.</summary>
    public List<OrderReport> Reports { get; } = [];

    public bool IsComplete { get; set; } = true;

    public void Start(PlannedStep step, TimeSpan now) => _active.Add(step);

    public void Report(PlannedStep step, OrderReport report) => Reports.Add(report);

    public void End(PlannedStep step, OrderReport report, TimeSpan time)
    {
        _ = _active.Remove(step);
        if (report.Result is PartResult.Rejected)
        {
            _ = WaitingParts.Add(step.Part);
        }
    }

    public void Arrive(string part, TimeSpan now)
    {
    }

    public TimeSpan? Look(TimeSpan now) => null;

    public bool CanStart(PlannedStep step) => !WaitingParts.Contains(step.Part);

    public bool NeedsPlan(TimeSpan now) => Next is not null;

    public Task<PlanChange> MakePlanAsync(CancellationToken cancellationToken)
    {
        Func<PlanChange> next = Next!;
        Next = null;
        WaitingParts.Clear();
        return Task.FromResult(next());
    }
}
