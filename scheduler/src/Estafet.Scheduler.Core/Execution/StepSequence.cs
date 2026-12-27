using Estafet.Scheduler.Planning;

namespace Estafet.Scheduler.Execution;

/// <summary>Finds the steps that must end before another step can start.</summary>
internal static class StepSequence
{
    /// <summary>
    /// Returns the last earlier step of the same part, the last earlier step that uses the same device
    /// or vehicle, and for a move, the last earlier step that empties the target place.
    /// </summary>
    /// <param name="step">The step.</param>
    /// <param name="earlier">All steps before it in the plan.</param>
    /// <param name="vehicles">How many transports the fleet manager can do at the same time.</param>
    public static IEnumerable<PlannedStep> StepsBefore(
        PlannedStep step, IReadOnlyList<PlannedStep> earlier, int vehicles)
    {
        PlannedStep?[] before =
        [
            earlier.LastOrDefault(other => other.Part == step.Part),
            step is TransportStep transport
                ? LastUseOfVehicle(transport, earlier, vehicles)
                : earlier.LastOrDefault(other => other.Device == step.Device),
            step is MoveStep { To: string target }
                ? earlier.LastOrDefault(other => other is MoveStep move && move.From == target)
                : null,
        ];
        return before.OfType<PlannedStep>().Distinct();
    }

    /// <summary>
    /// A transport starts when a vehicle is free for it. Without this rule, a later transport could
    /// take the last vehicle, and an earlier one, for which an arm waits, would never start.
    /// </summary>
    private static TransportStep? LastUseOfVehicle(
        TransportStep step, IReadOnlyList<PlannedStep> earlier, int vehicles) =>
        step.Task is TransportTask.BringVehicle
            ? earlier.OfType<TransportStep>()
                .Where(other => other.Task is TransportTask.ReleaseVehicle)
                .Reverse()
                .ElementAtOrDefault(vehicles - 1)
            : null;
}
