using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Planning;

/// <summary>
/// Makes the plan of a run. A simple rule makes a complete plan first, and the optimizer improves it.
/// Each plan goes through the check, so a wrong plan never starts.
/// </summary>
internal sealed class Planner(IScheduleOptimizer optimizer)
{
    /// <summary>How many sequences of the parts the planner tries when the parts block each other in the
    /// sequence of the run. Each one needs some milliseconds.</summary>
    private const int _otherSequences = 200;

    /// <summary>Makes a plan for all parts of a run.</summary>
    public PlanningResult MakePlan(RunFile run) =>
        RouteFinder.Find(run, FactoryState.AtStart(run)) switch
        {
            Checked<PlanningProblem>.Valid(PlanningProblem problem) => MakePlan(problem),
            Checked<PlanningProblem>.NotValid(string reason) =>
                new PlanningResult.NotPossible(reason),
            _ => throw new InvalidOperationException("The result of the check is unknown."),
        };

    private PlanningResult MakePlan(PlanningProblem problem)
    {
        string? error = null;
        foreach (PlanningProblem sequence in SequencesOf(problem))
        {
            PlanMeasure measure = new(sequence);
            Checked<Candidate>[] plans = [.. measure.FollowRule(null)];
            error ??= PlanMeasure.ErrorIn(plans);
            if (PlanMeasure.CorrectOnes(plans).FirstOrDefault() is Candidate simpleRule)
            {
                // The simple rule has no extra care and the most parts in process.
                plans = [.. measure.FollowRules()];
                Candidate start = PlanMeasure.BestOf([simpleRule, .. PlanMeasure.CorrectOnes(plans)]);
                return measure.Improve(
                    start, optimizer, simpleRule.Plan, error ?? PlanMeasure.ErrorIn(plans));
            }
        }

        return new PlanningResult.NotPossible(
            error ?? "The parts block each other, because an area has too few waiting places.");
    }

    /// <summary>Returns the parts in the sequence of the run, and then in different sequences. The rule
    /// prefers the first parts, so another sequence can help when the parts block each other.</summary>
    private static IEnumerable<PlanningProblem> SequencesOf(PlanningProblem problem)
    {
        yield return problem;
        // The same run must give the same plan, so the start number is constant.
        Random random = new(1);
        for (int count = 0; count < _otherSequences; count++)
        {
            PartRoute[] routes = [.. problem.Routes];
#pragma warning disable CA5394 // The sequence is no secret.
            random.Shuffle(routes);
#pragma warning restore CA5394
            yield return problem with { Routes = routes };
        }
    }
}
