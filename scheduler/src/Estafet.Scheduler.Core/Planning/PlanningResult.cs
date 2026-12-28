namespace Estafet.Scheduler.Planning;

/// <summary>What a planner found.</summary>
internal abstract record PlanningResult
{
    /// <summary>There is a plan that obeys all rules.</summary>
    /// <param name="Best">The best plan.</param>
    /// <param name="SimpleRule">What the simple rule would do. It is only for the comparison.</param>
    /// <param name="Problem">Why the planner could not use a better plan, or null without a problem.
    /// </param>
    internal sealed record Found(MeasuredSteps Best, MeasuredSteps SimpleRule, string? Problem = null)
        : PlanningResult;

    internal sealed record NotPossible(string Reason) : PlanningResult;
}

/// <summary>The steps of a plan that obeys all rules. The first steps start at zero.</summary>
internal sealed record MeasuredSteps(IReadOnlyList<PlannedStep> Steps, PlanQuality Quality);
