using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;
using Microsoft.Extensions.Logging.Abstractions;

namespace Estafet.Scheduler.Tests;

public sealed class PlanUpdaterTests
{
    private const double _cost = 0.1;

    private readonly CpSatOptimizer _optimizer = new(
        SearchLimits.ForNewPlan(42), TimeProvider.System, NullLogger<CpSatOptimizer>.Instance);

    /// <summary>The earlier plan with the change in it must also be correct without a search.</summary>
    [Fact]
    public void Random_changes_get_plans_that_obey_the_rules()
    {
        (int Found, int Total) plans = UpdateRandomPlans(
            new PlanUpdater(new NoSearch(), _cost), new RandomFactory(20261228), runs: 400, maxParts: 8);

        // In a few factories, a new part blocks the others.
        Assert.InRange(plans.Total, 800, 2000);
        Assert.InRange(plans.Found, 0.98 * plans.Total, plans.Total);
    }

    [Fact]
    public void Random_changes_get_better_plans_that_obey_the_rules()
    {
        (int Found, int Total) plans = UpdateRandomPlans(
            new PlanUpdater(_optimizer, _cost),
            new RandomFactory(20261229),
            runs: 30,
            maxParts: 8);

        Assert.InRange(plans.Found, 0.95 * plans.Total, plans.Total);
    }

    private static (int Found, int Total) UpdateRandomPlans(
        PlanUpdater updater, RandomFactory factories, int runs, int maxParts)
    {
        Planner planner = new(new NoSearch());
        Random random = new(1);
        (int found, int total) = (0, 0);
        for (int number = 0; number < runs; number++)
        {
            RunFile run = factories.Next(maxParts);
            run = run with
            {
                Parts =
                [
                    .. run.Parts.Select(part => random.Next(4) == 0
                        ? part with { Arrival = TimeSpan.FromMinutes(1) }
                        : part),
                ],
            };
            if (planner.MakePlan(run) is not PlanningResult.Found first)
            {
                continue;
            }

            RandomRun progress = new(run, first.Best.Steps, number);
            for (int change = 0; change < 5; change++)
            {
                progress.GoTo(progress.Now + TimeSpan.FromSeconds(1 + random.Next(150)));
                if (random.Next(2) == 0)
                {
                    progress.ChangeAnyPart();
                }

                total++;
                PlanningResult result = updater.UpdatePlan(
                    run, progress.State, progress.Remaining, progress.NextNumber);
                if (result is not PlanningResult.Found plan)
                {
                    TestContext.Current.TestOutputHelper?.WriteLine($"{number}.{change}: {result}");
                    break;
                }

                Assert.True(plan.Error is null, $"Run {number}, change {change}: {plan.Error}");
                _ = Assert.IsType<Checked<PlanQuality>.Valid>(
                    PlanCheck.Check(run, progress.State, plan.Best.Steps));
                found++;
                progress.Use(plan.Best.Steps, progress.Now);
            }
        }

        return (found, total);
    }

    /// <summary>Gives the start back, so that the test sees the plan before the search.</summary>
    private sealed class NoSearch : IScheduleOptimizer
    {
        public Checked<SearchResult> Improve(
            PlanningProblem problem, Schedule start, Stability? stability = null) =>
            new Checked<SearchResult>.Valid(new SearchResult(start));
    }
}
