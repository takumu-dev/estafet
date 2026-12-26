using Estafet.Scheduler.Planning;

namespace Estafet.Scheduler.Execution;

/// <summary>Finds the steps that must end before another step can start.</summary>
internal static class StepSequence
{
    /// <summary>
    /// Returns the last earlier step of the same part, the last earlier step of the same device, and
    /// for a move, the last earlier step that empties the target place.
    /// </summary>
    public static IEnumerable<PlannedStep> StepsBefore(
        PlannedStep step, IReadOnlyList<PlannedStep> earlier)
    {
        PlannedStep?[] before =
        [
            earlier.LastOrDefault(other => other.Part == step.Part),
            earlier.LastOrDefault(other => other.Device == step.Device),
            step is MoveStep move
                ? earlier.LastOrDefault(other => other is MoveStep { From: var from } && from == move.To)
                : null,
        ];
        return before.OfType<PlannedStep>().Distinct();
    }
}
