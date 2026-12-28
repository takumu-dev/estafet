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

    private PlanningResult MakePlan(PlanningProblem problem)
    {
        string? error = null;
        foreach (PlanningProblem sequence in SequencesOf(problem))
        {
            Checked<Candidate>[] plans = [.. FollowRule(sequence, null)];
            error ??= ErrorIn(plans);
            if (CorrectOnes(plans).FirstOrDefault() is Candidate simpleRule)
            {
                return Improve(sequence, simpleRule, error);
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

    /// <param name="problem">The ways of the parts.</param>
    /// <param name="simpleRule">The plan of the plain rule, with no extra care and with the most parts in
    /// process.</param>
    /// <param name="error">What was wrong in an earlier plan, or null without an error.</param>
    private PlanningResult Improve(PlanningProblem problem, Candidate simpleRule, string? error)
    {
        Checked<Candidate>[] plans = [.. _extraWaits.SelectMany(extra => FollowRule(problem, extra))];
        Candidate start = CorrectOnes(plans).Aggregate(
            simpleRule, (best, next) => next.Plan.Quality.IsBetterThan(best.Plan.Quality) ? next : best);
        Checked<Candidate> better = optimizer.Improve(problem, start.Schedule)
            .AndThen(schedule => Measure(problem, schedule));
        Candidate best = CorrectOnes([better])
            .FirstOrDefault(plan => plan.Plan.Quality.IsBetterThan(start.Plan.Quality)) ?? start;
        return new PlanningResult.Found(best.Plan, simpleRule.Plan, error ?? ErrorIn([.. plans, better]));
    }

    private static IEnumerable<Candidate> CorrectOnes(IEnumerable<Checked<Candidate>> plans) =>
        plans.OfType<Checked<Candidate>.Valid>().Select(plan => plan.Value);

    private static string? ErrorIn(IEnumerable<Checked<Candidate>> plans) =>
        plans.OfType<Checked<Candidate>.NotValid>().FirstOrDefault()?.Reason;

    /// <summary>Returns the schedules of the simple rule. The one with the most parts in process is the
    /// first. With fewer parts in process, the parts block each other less frequently.</summary>
    private static IEnumerable<Checked<Candidate>> FollowRule(PlanningProblem problem, TimeSpan? extraWait) =>
        from fewer in Enumerable.Range(0, Math.Max(1, problem.Routes.Count))
        let settings = new RuleSettings(problem.Routes.Count - fewer, extraWait)
        let schedule = FirstComeFirstServed.MakeSchedule(problem, settings)
        where schedule is not null
        select Measure(problem, schedule);

    private static Checked<Candidate> Measure(PlanningProblem problem, Schedule schedule)
    {
        IReadOnlyList<PlannedStep> steps = StepWriter.Write(problem, schedule);
        return PlanCheck
            .Check(problem.Run, [.. problem.Routes.Select(route => route.Part)], steps)
            .AndThen(quality =>
                new Checked<Candidate>.Valid(
                    new Candidate(schedule, new MeasuredSteps(steps, quality))));
    }

    /// <summary>A schedule that obeys all rules.</summary>
    private sealed record Candidate(Schedule Schedule, MeasuredSteps Plan);
}
