namespace Estafet.Scheduler.Planning;

/// <summary>The times and the selected devices for all routes of a <see cref="PlanningProblem"/>. The
/// times start with zero.</summary>
/// <param name="Parts">One entry for each route, in the same sequence.</param>
internal sealed record Schedule(IReadOnlyList<ScheduledPart> Parts);

/// <summary>The times of one part.</summary>
/// <param name="Movements">One entry for each movement of the route.</param>
/// <param name="Selected">For each stop, the name of the machine or the vehicle. The other stops have
/// an empty text.</param>
internal sealed record ScheduledPart(
    IReadOnlyList<MovementTimes> Movements, IReadOnlyList<string> Selected);

/// <summary>When a movement starts. With a wait between the stops, there are two movements.</summary>
/// <param name="Leave">The start of the movement that takes the part from its stop.</param>
/// <param name="Arrive">The start of the movement that takes the part to its next stop. Without a wait,
/// it is the same movement.</param>
internal sealed record MovementTimes(TimeSpan Leave, TimeSpan Arrive)
{
    public bool Waits => Leave != Arrive;
}
