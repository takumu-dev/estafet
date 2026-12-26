namespace Estafet.Scheduler.Planning;

/// <summary>What a planner found.</summary>
internal abstract record PlanningResult
{
    internal sealed record Found(IReadOnlyList<PlannedStep> Steps) : PlanningResult;

    internal sealed record NotPossible(string Reason) : PlanningResult;
}
