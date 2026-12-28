using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Planning;

/// <summary>
/// Makes the plan of a run. A simple rule makes a complete plan first, and the optimizer improves it.
/// Each plan goes through the check, so a wrong plan never starts.
/// </summary>
internal sealed class Planner(IScheduleOptimizer optimizer)
{
    /// <summary>How careful the simple rule can be before a time limit. No value is the best one for all
    /// runs, so the planner tries all of them.</summary>
    private static readonly TimeSpan?[] _extraWaits =
        [null, TimeSpan.Zero, TimeSpan.FromSeconds(150), TimeSpan.FromSeconds(300)];

    /// <summary>How many sequences of the parts the planner tries when the parts block each other in the
    /// sequence of the run. Each one needs some milliseconds.</summary>
    private const int _otherSequences = 200;

    /// <summary>Makes a plan for all parts of a run.</summary>
    public PlanningResult MakePlan(RunFile run) =>
        RouteFinder.Find(run, run.Parts) switch
        {
            Checked<PlanningProblem>.Valid(PlanningProblem problem) => MakePlan(problem),
            Checked<PlanningProblem>.NotValid(string reason) =>
                new PlanningResult.NotPossible(reason),
            _ => throw new InvalidOperationException("The result of the check is unknown."),
        };

    private PlanningResult MakePlan(PlanningProblem problem) => SequencesOf(problem)
        .FirstOrDefault(sequence => FollowRule(sequence, null).Any()) is PlanningProblem possible
            ? Improve(possible)
            : new PlanningResult.NotPossible(
                "The parts block each other, because an area has too few waiting places.");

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

    private PlanningResult Improve(PlanningProblem problem)
    {
        Candidate[] candidates = [.. _extraWaits.SelectMany(extra => FollowRule(problem, extra))];
        // The first candidates have no extra care, and the first of them has the most parts in process.
        // This is the plain rule.
        Candidate simpleRule = candidates[0];
        Candidate start = candidates.Aggregate(
            (best, next) => next.Plan.Quality.IsBetterThan(best.Plan.Quality) ? next : best);
        return Measure(problem, optimizer.Improve(problem, start.Schedule)) switch
        {
            Checked<MeasuredSteps>.Valid(MeasuredSteps better)
                when better.Quality.IsBetterThan(start.Plan.Quality) =>
                new PlanningResult.Found(better, simpleRule.Plan),
            Checked<MeasuredSteps>.NotValid(string reason) =>
                new PlanningResult.Found(start.Plan, simpleRule.Plan, reason),
            _ => new PlanningResult.Found(start.Plan, simpleRule.Plan),
        };
    }

    /// <summary>Returns the correct schedules of the simple rule. The one with the most parts in process
    /// is the first. With fewer parts in process, the parts block each other less frequently.</summary>
    private static IEnumerable<Candidate> FollowRule(PlanningProblem problem, TimeSpan? extraWait) =>
        from fewer in Enumerable.Range(0, Math.Max(1, problem.Routes.Count))
        let settings = new RuleSettings(problem.Routes.Count - fewer, extraWait)
        let schedule = FirstComeFirstServed.MakeSchedule(problem, settings)
        where schedule is not null
        let plan = (Measure(problem, schedule) as Checked<MeasuredSteps>.Valid)?.Value
        where plan is not null
        select new Candidate(schedule, plan);

    private static Checked<MeasuredSteps> Measure(PlanningProblem problem, Schedule schedule)
    {
        IReadOnlyList<PlannedStep> steps = StepWriter.Write(problem, schedule);
        return PlanCheck
            .Check(problem.Run, [.. problem.Routes.Select(route => route.Part)], steps)
            .AndThen(quality =>
                new Checked<MeasuredSteps>.Valid(new MeasuredSteps(steps, quality)));
    }

    /// <summary>A schedule that obeys all rules.</summary>
    private sealed record Candidate(Schedule Schedule, MeasuredSteps Plan);
}
