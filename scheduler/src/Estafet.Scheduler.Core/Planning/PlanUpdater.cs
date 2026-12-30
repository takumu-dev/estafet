using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Planning;

/// <summary>
/// Makes a new plan during a run. The earlier plan with the change in it is the start, and the optimizer
/// improves it. Each plan goes through the check, so a wrong plan never starts.
/// </summary>
/// <param name="optimizer">Searches for a better plan.</param>
/// <param name="costOfChange">How many seconds shorter the plan must become for each second that a step
/// moves.</param>
/// <param name="time">Measures the time that a plan needs.</param>
internal sealed class PlanUpdater(IScheduleOptimizer optimizer, double costOfChange, TimeProvider time)
{
    /// <summary>In tests with many late steps, a larger cost made the runs much longer, because the cost of
    /// all later steps comes together. Without a cost, many steps moved for almost no better plan.</summary>
    public const double StandardCost = 0.01;

    /// <summary>Makes a plan for all steps that did not start.</summary>
    /// <param name="run">The factory and the scenario.</param>
    /// <param name="state">Where all parts and vehicles are.</param>
    /// <param name="remaining">The steps of the earlier plan that did not start, with times relative to
    /// the state.</param>
    /// <param name="firstNumber">The number of the first step of the new plan.</param>
    /// <param name="timeLimit">The time for the complete plan, or null when the run waits for it.</param>
    public PlanningResult UpdatePlan(
        RunFile run,
        FactoryState state,
        IReadOnlyList<PlannedStep> remaining,
        int firstNumber,
        TimeSpan? timeLimit = null)
    {
        long begin = time.GetTimestamp();
        return RouteFinder.Find(run, state, EndsOf(run, state, remaining)) switch
        {
            Checked<PlanningProblem>.Valid(PlanningProblem problem) => UpdatePlan(
                problem,
                PlanForecast.Make(run, problem.State, remaining),
                firstNumber,
                () => timeLimit - time.GetElapsedTime(begin)),
            Checked<PlanningProblem>.NotValid(string reason) =>
                new PlanningResult.NotPossible(reason),
            _ => throw new InvalidOperationException("The result of the check is unknown."),
        };
    }

    private PlanningResult UpdatePlan(
        PlanningProblem problem,
        IReadOnlyList<PlannedStep> remaining,
        int firstNumber,
        Func<TimeSpan?> timeLeft)
    {
        (Schedule earlier, IReadOnlyList<ScheduledPart?> times) = EarlierPlan.Change(problem, remaining);
        PlanMeasure measure = new(problem, new Stability(times, costOfChange), firstNumber);
        Checked<Candidate> changed = measure.Measure(earlier);
        // The rule makes other sequences. They help when a new part must not wait until the end, or when
        // the earlier plan is not possible any more.
        bool isSameWork = times.Zip(problem.Routes).All(
            part => part.First is not null || part.Second.Movements.Count == 0);
        Checked<Candidate>[] plans = isSameWork && changed is Checked<Candidate>.Valid
            ? [changed]
            : [changed, .. measure.FollowRules()];
        Candidate[] correct = [.. PlanMeasure.CorrectOnes(plans)];
        // The earlier plan possibly has no correct place for a new or a rejected part. All other wrong
        // plans are errors.
        string? error = PlanMeasure.ErrorIn(isSameWork ? plans : plans.Skip(1));
        return correct.Length == 0
            ? new PlanningResult.NotPossible(error ?? "The parts block each other.")
            : measure.Improve(
                PlanMeasure.BestOf(correct), optimizer, null, error, timeLeft());
    }

    /// <summary>Returns the places where the earlier plan ends each part.</summary>
    private static Dictionary<string, string> EndsOf(
        RunFile run, FactoryState state, IReadOnlyList<PlannedStep> remaining)
    {
        ILookup<string, string?> targets =
            remaining.OfType<CarryStep>().ToLookup(step => step.Part, step => step.To);
        return state.Parts
            .Where(part => part.Phase is PartPhase.InProcess)
            .Select(part => (part.Part, End: targets[part.Part.Name].LastOrDefault()))
            .Where(entry => entry.End is not null
                && run.Places.Single(place => place.Name == entry.End).Type == entry.Part.EndType)
            .ToDictionary(entry => entry.Part.Name, entry => entry.End!);
    }
}
