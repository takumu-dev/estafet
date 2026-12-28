using Estafet.Scheduler.Planning;

namespace Estafet.Scheduler.Execution;

/// <summary>Finds the steps that must end before another step can start.</summary>
internal static class StepSequence
{
    /// <summary>
    /// Returns the last earlier step of the same part, the last earlier step that uses the same device
    /// or vehicle, and when the step carries a part, the last earlier step that empties the target place.
    /// </summary>
    /// <param name="step">The step.</param>
    /// <param name="earlier">All steps before it in the plan.</param>
    public static IEnumerable<PlannedStep> StepsBefore(
        PlannedStep step, IReadOnlyList<PlannedStep> earlier)
    {
        PlannedStep?[] before = step switch
        {
            TransportStep { Task: TransportTask.BringVehicle } bring =>
            [
                // The plan gives a part to a vehicle only when the vehicle is free. Without this rule, a
                // later transport could take the last vehicle, and an earlier one, for which an arm
                // waits, would never start.
                LastRelease(earlier, other => other.Vehicle == bring.Vehicle),
                // The arms know a transport by its part.
                LastRelease(earlier, other => other.Part == bring.Part),
            ],
            TransportStep =>
            [
                LastOf(step.Part, earlier),
                earlier.LastOrDefault(other => other is TransportStep && other.Part == step.Part),
            ],
            _ =>
            [
                LastOf(step.Part, earlier),
                earlier.LastOrDefault(other => other.Device == step.Device),
                step is CarryStep { To: string target }
                    ? earlier.LastOrDefault(other => other is CarryStep carry && carry.From == target)
                    : null,
                step is CarryStep { To: null }
                    ? earlier.LastOrDefault(other => other.Part == step.Part
                        && other is TransportStep { Task: TransportTask.BringVehicle })
                    : null,
            ],
        };
        return before.OfType<PlannedStep>().Distinct();
    }

    /// <summary>Returns the last step that needs the part. A vehicle comes and leaves without it, so the
    /// part can do a different step at the same time.</summary>
    private static PlannedStep? LastOf(string part, IReadOnlyList<PlannedStep> earlier) =>
        earlier.LastOrDefault(other => other.Part == part
            && other is not TransportStep { Task: not TransportTask.Drive });

    private static TransportStep? LastRelease(
        IReadOnlyList<PlannedStep> earlier, Func<TransportStep, bool> isIt) =>
        earlier.OfType<TransportStep>().LastOrDefault(
            other => other.Task is TransportTask.ReleaseVehicle && isIt(other));
}
