namespace Estafet.Scheduler.Planning;

/// <summary>What a planner found.</summary>
internal abstract record PlanningResult
{
    /// <summary>There is a plan that obeys all rules.</summary>
    /// <param name="Best">The best plan.</param>
    /// <param name="SimpleRule">What the simple rule would do. It is only for the comparison, and only the
    /// first plan of a run has it.</param>
    /// <param name="Error">What was wrong in a plan that the planner made and does not use, or null
    /// without an error.</param>
    /// <param name="StoppedByTime">The computer was too slow for the full search. Thus the same run can get
    /// a different plan the next time.</param>
    internal sealed record Found(
        MeasuredSteps Best,
        MeasuredSteps? SimpleRule,
        string? Error = null,
        bool StoppedByTime = false)
        : PlanningResult;

    internal sealed record NotPossible(string Reason) : PlanningResult;
}

/// <summary>The steps of a plan that obeys all rules. The first steps start at zero.</summary>
internal sealed record MeasuredSteps(IReadOnlyList<PlannedStep> Steps, PlanQuality Quality);
