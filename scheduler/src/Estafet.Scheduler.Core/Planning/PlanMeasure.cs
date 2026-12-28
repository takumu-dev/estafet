using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Planning;

/// <summary>A schedule that obeys all rules, with its steps.</summary>
internal sealed record Candidate(Schedule Schedule, MeasuredSteps Plan);

/// <summary>Writes the steps of the schedules for one problem, and checks and compares them.</summary>
/// <param name="problem">The ways of the parts.</param>
/// <param name="stability">The cost of each change of an earlier plan, or null without one.</param>
/// <param name="firstNumber">The number of the first step.</param>
internal sealed class PlanMeasure(
    PlanningProblem problem, Stability? stability = null, int firstNumber = 1)
{
    /// <summary>How careful the simple rule can be before a time limit. No value is the best one for all
    /// runs, so the planner tries all of them.</summary>
    private static readonly TimeSpan?[] _extraWaits =
        [null, TimeSpan.Zero, TimeSpan.FromSeconds(150), TimeSpan.FromSeconds(300)];

    public Checked<Candidate> Measure(Schedule schedule)
    {
        IReadOnlyList<PlannedStep> steps = StepWriter.Write(problem, schedule, firstNumber);
        return PlanCheck
            .Check(problem.Run, problem.State, steps)
            .AndThen(quality => new Checked<Candidate>.Valid(new Candidate(
                schedule,
                new MeasuredSteps(steps, quality with
                {
                    CostOfChanges = stability?.CostOf(problem, schedule) ?? TimeSpan.Zero,
                }))));
    }

    /// <summary>Returns the plans of the simple rule with each value of its care.</summary>
    public IEnumerable<Checked<Candidate>> FollowRules() => _extraWaits.SelectMany(FollowRule);

    /// <summary>Returns the plans of the simple rule. The one with the most parts in process is the
    /// first. With fewer parts in process, the parts block each other less frequently.</summary>
    public IEnumerable<Checked<Candidate>> FollowRule(TimeSpan? extraWait) =>
        from fewer in Enumerable.Range(0, Math.Max(1, problem.Routes.Count))
        let settings = new RuleSettings(problem.Routes.Count - fewer, extraWait)
        let schedule = FirstComeFirstServed.MakeSchedule(problem, settings)
        where schedule is not null
        select Measure(schedule);

    /// <summary>Searches for a plan that is better than the start.</summary>
    /// <param name="start">The first plan.</param>
    /// <param name="optimizer">Does the search.</param>
    /// <param name="simpleRule">What the simple rule would do, if this is interesting.</param>
    /// <param name="error">What was wrong in an earlier plan, or null without an error.</param>
    /// <param name="timeUsed">How much of the time for the plan was necessary until now.</param>
    public PlanningResult.Found Improve(
        Candidate start,
        IScheduleOptimizer optimizer,
        MeasuredSteps? simpleRule,
        string? error,
        TimeSpan timeUsed = default)
    {
        Checked<SearchResult> result =
            optimizer.Improve(problem, start.Schedule, stability, timeUsed);
        Checked<Candidate> better = result.AndThen(found => Measure(found.Schedule));
        Candidate best = CorrectOnes([better])
            .FirstOrDefault(plan => plan.Plan.Quality.IsBetterThan(start.Plan.Quality)) ?? start;
        return new PlanningResult.Found(
            best.Plan,
            simpleRule,
            error ?? ErrorIn([better]),
            result is Checked<SearchResult>.Valid { Value.StoppedByTime: true });
    }

    public static Candidate BestOf(IEnumerable<Candidate> plans) => plans.Aggregate(
        (best, next) => next.Plan.Quality.IsBetterThan(best.Plan.Quality) ? next : best);

    public static IEnumerable<Candidate> CorrectOnes(IEnumerable<Checked<Candidate>> plans) =>
        plans.OfType<Checked<Candidate>.Valid>().Select(plan => plan.Value);

    public static string? ErrorIn(IEnumerable<Checked<Candidate>> plans) =>
        plans.OfType<Checked<Candidate>.NotValid>().FirstOrDefault()?.Reason;
}
