namespace Estafet.Scheduler.Planning;

/// <summary>How good a plan is. The sequence of the values is the sequence of the goals: a later value
/// counts only when all values before it are equal.</summary>
/// <param name="Rejected">Parts with a wait that is longer than the maximum time of a limit.</param>
/// <param name="Late">Waits that are longer than the planned time of a limit.</param>
/// <param name="TotalTime">The time from the start of the plan until the last part is at its end.</param>
/// <param name="CostOfChanges">What the changes of an earlier plan cost. It counts together with the total
/// time.</param>
internal sealed record PlanQuality(
    int Rejected, int Late, TimeSpan TotalTime, TimeSpan CostOfChanges = default)
{
    public bool IsBetterThan(PlanQuality other) =>
        (Rejected, Late, TotalTime + CostOfChanges).CompareTo(
            (other.Rejected, other.Late, other.TotalTime + other.CostOfChanges)) < 0;
}
