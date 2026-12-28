namespace Estafet.Scheduler.Planning;

/// <summary>
/// Calculates a total time that no plan can beat. One device is always the slowest one: before its first
/// use, a part must come to it. Then it does all its work, and after its last use, a part must go to its
/// end. The solver stops immediately when it finds a plan with this time.
/// </summary>
internal static class ShortestTime
{
    public static TimeSpan For(PlanningProblem problem)
    {
        Use[] uses = [.. problem.Routes.SelectMany(UsesOf)];
        TimeSpan longestPart = uses
            .Select(use => use.Before + use.Duration + use.After)
            .DefaultIfEmpty()
            .Max();
        TimeSpan slowestDevice = uses
            .GroupBy(use => use.Devices)
            .Select(group => group.Min(use => use.Before)
                + (group.Aggregate(TimeSpan.Zero, (sum, use) => sum + use.Duration)
                    / group.First().Count)
                + group.Min(use => use.After))
            .DefaultIfEmpty()
            .Max();
        return PlanTime.RoundDown(longestPart > slowestDevice ? longestPart : slowestDevice);
    }

    private static IEnumerable<Use> UsesOf(PartRoute route)
    {
        // Each movement and each stop after it, without any wait.
        TimeSpan[] parts =
        [
            .. route.Movements.Select((movement, index) =>
                movement.Duration + route.Stops[index + 1].Duration),
        ];
        TimeSpan all = parts.Aggregate(TimeSpan.Zero, (sum, time) => sum + time);
        TimeSpan before = TimeSpan.Zero;
        for (int index = 0; index < parts.Length; index++)
        {
            TimeSpan movement = route.Movements[index].Duration;
            yield return new Use(
                route.Movements[index].Device, 1, before, movement, all - before - movement);
            if (route.Stops[index + 1] is ProcessStop process)
            {
                // The machine also waits for the arm that brings the part and takes it away.
                TimeSpan duration = parts[index] + route.Movements[index + 1].Duration;
                yield return new Use(
                    string.Join(' ', process.Machines.Select(machine => machine.Name)),
                    process.Machines.Count,
                    before,
                    duration,
                    all - before - duration);
            }

            before += parts[index];
        }
    }

    /// <summary>What a part needs from a device.</summary>
    /// <param name="Devices">The devices that can do it.</param>
    /// <param name="Count">How many devices these are.</param>
    /// <param name="Before">The shortest time from the start of the plan.</param>
    /// <param name="Duration">How long the device cannot do anything else.</param>
    /// <param name="After">The shortest time until the part is at its end.</param>
    private sealed record Use(
        string Devices, int Count, TimeSpan Before, TimeSpan Duration, TimeSpan After);
}
