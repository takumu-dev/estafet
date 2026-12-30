namespace Estafet.Scheduler.Planning;

/// <summary>
/// Keeps a new plan near the earlier one. Each machine step that moves has a small cost, so the plan
/// changes only when the gain is larger. The cost is a part of the last goal, thus it never causes a
/// rejected part or a late process.
/// </summary>
/// <param name="Earlier">The times of the earlier plan, with one entry for each part. A part without an
/// earlier time has none.</param>
/// <param name="Cost">How many seconds shorter the plan must become for each second that a step moves.
/// </param>
internal sealed record Stability(IReadOnlyList<ScheduledPart?> Earlier, double Cost)
{
    /// <summary>Returns the cost of a schedule.</summary>
    public TimeSpan CostOf(PlanningProblem problem, Schedule schedule)
    {
        TimeSpan moved = TimeSpan.Zero;
        foreach ((PartRoute route, ScheduledPart times, ScheduledPart? earlier)
            in problem.Routes.Zip(schedule.Parts, Earlier))
        {
            foreach (int stop in earlier is null ? [] : route.ProcessStops)
            {
                moved += (route.ArrivalAt(stop, times) - route.ArrivalAt(stop, earlier!)).Duration();
            }
        }

        return Cost * moved;
    }
}
