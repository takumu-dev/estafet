using System.Diagnostics;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;
using Microsoft.Extensions.Logging.Abstractions;

namespace Estafet.Scheduler.Tests;

public sealed class PlanUpdaterTests
{
    /// <summary>The devices get no new orders during the search.</summary>
    private static readonly TimeSpan _speedLimit = TimeSpan.FromSeconds(2);

    private readonly CpSatOptimizer _optimizer = new(
        SearchLimits.ForNewPlan(42), TimeProvider.System, NullLogger<CpSatOptimizer>.Instance);

    /// <summary>The earlier plan with the change in it must also be correct without a search.</summary>
    [Fact]
    public void Random_changes_get_plans_that_obey_the_rules()
    {
        (int Found, int Total) plans = UpdateRandomPlans(
            new PlanUpdater(new NoSearch(), PlanUpdater.StandardCost),
            new RandomFactory(20261228),
            runs: 400,
            maxParts: 8);

        // In a few factories, an area has only one waiting place, and a part that ends there blocks it.
        Assert.InRange(plans.Total, 800, 2000);
        Assert.InRange(plans.Found, 0.99 * plans.Total, plans.Total);
    }

    [Fact]
    public void Random_changes_get_better_plans_that_obey_the_rules()
    {
        (int Found, int Total) plans = UpdateRandomPlans(
            new PlanUpdater(_optimizer, PlanUpdater.StandardCost),
            new RandomFactory(20261229),
            runs: 30,
            maxParts: 8);

        Assert.InRange(plans.Found, 0.95 * plans.Total, plans.Total);
    }

    [Fact]
    public void A_new_plan_for_twelve_parts_is_ready_before_the_speed_limit()
    {
        RunFile run = Assert.IsType<Checked<RunFile>.Valid>(
            RunFileReader.Read(Example.RunFileWithTwelvePartsPath)).Value;
        PlanUpdater updater = new(_optimizer, PlanUpdater.StandardCost);
        PlanningResult.Found first =
            Assert.IsType<PlanningResult.Found>(new Planner(new NoSearch()).MakePlan(run));
        RandomRun progress = new(run, first.Best.Steps, seed: 1);
        for (int change = 0; change < 20; change++)
        {
            progress.GoTo(progress.Now + TimeSpan.FromMinutes(3));
            var watch = Stopwatch.StartNew();

            PlanningResult result = updater.UpdatePlan(
                run, progress.State, progress.Remaining, progress.NextNumber);

            Assert.InRange(watch.Elapsed, TimeSpan.Zero, _speedLimit);
            progress.Use(Assert.IsType<PlanningResult.Found>(result).Best.Steps, progress.Now);
        }
    }

    [Fact]
    public void With_a_cost_for_each_change_fewer_processes_move()
    {
        TimeSpan free = TimeSpan.Zero;
        TimeSpan withCost = TimeSpan.Zero;
        foreach ((RunFile run, RandomRun progress) in LateRuns(new RandomFactory(20261230), count: 40))
        {
            free += Moved(run, progress, cost: 0);
            withCost += Moved(run, progress, PlanUpdater.StandardCost);
        }

        Assert.True(withCost < free, $"With the cost: {withCost}. Without it: {free}.");
    }

    [Fact]
    public void The_cost_of_changes_never_causes_a_rejected_part_or_a_late_process()
    {
        int plans = 0;
        foreach ((RunFile run, RandomRun progress) in LateRuns(new RandomFactory(20261231), count: 40))
        {
            PlanQuality free = Update(run, progress, cost: 0).Quality;
            PlanQuality withCost = Update(run, progress, cost: 100).Quality;

            Assert.Equal((free.Rejected, free.Late), (withCost.Rejected, withCost.Late));
            plans += free.Rejected + free.Late > 0 ? 1 : 0;
        }

        // Without late processes, the test would show nothing.
        Assert.True(plans > 0);
    }

    [Fact]
    public void A_rejected_part_leaves_its_machine_when_the_only_vehicle_waits_for_a_part_that_needs_it()
    {
        RunFile run = RunWithRejectPlace();
        FactoryState state = FactoryState.AtStart(run) with
        {
            Parts =
            [
                new PartState(run.Parts[0], PartPhase.Rejected, "cnc-1", TimeSpan.Zero, StepsDone: 1),
                new PartState(run.Parts[1], PartPhase.InProcess, "rack-2", TimeSpan.Zero),
            ],
            Vehicles =
            [
                new VehicleState(
                    "vehicle-1",
                    "machining",
                    TimeSpan.Zero,
                    new VehicleWork("B2", "machining", "inspection", VehicleTask.Load)),
            ],
        };

        PlanningResult result = new PlanUpdater(new NoSearch(), PlanUpdater.StandardCost)
            .UpdatePlan(run, state, [], firstNumber: 1);

        MoveStep first = Assert.IsType<PlanningResult.Found>(result).Best.Steps.OfType<MoveStep>().First();
        Assert.Equal(("B1", "cnc-1", "rack-1"), (first.Part, first.From, first.To));
    }

    private static RunFile RunWithRejectPlace()
    {
        RunFile run = Example.RunInTwoAreas(parts: 2, vehicles: 1);
        return run with
        {
            Places = [.. run.Places, Example.Place("reject-1", "inspection", PlaceType.Reject)],
        };
    }

    /// <summary>Returns runs with late steps that need a new plan.</summary>
    private static IEnumerable<(RunFile Run, RandomRun Progress)> LateRuns(
        RandomFactory factories, int count)
    {
        Planner planner = new(new NoSearch());
        for (int number = 0; number < count; number++)
        {
            RunFile run = factories.Next(maxParts: 5);
            if (planner.MakePlan(run) is PlanningResult.Found first)
            {
                RandomRun progress = new(run, first.Best.Steps, number);
                progress.GoTo(TimeSpan.FromMinutes(2));
                if (progress.Remaining.Count > 0)
                {
                    yield return (run, progress);
                }
            }
        }
    }

    /// <summary>With this work, the solver proves that each of these small plans is the best one.
    /// </summary>
    private static MeasuredSteps Update(RunFile run, RandomRun progress, double cost) =>
        Assert.IsType<PlanningResult.Found>(
            new PlanUpdater(
                new CpSatOptimizer(
                    new SearchLimits(42, ProofWork: 10, ImprovementWork: 1, TimeSpan.FromMinutes(10)),
                    TimeProvider.System,
                    NullLogger<CpSatOptimizer>.Instance),
                cost)
            .UpdatePlan(run, progress.State, progress.Remaining, progress.NextNumber)).Best;

    /// <summary>Returns how far all processes move from the plan that has only the late steps in it.
    /// </summary>
    private static TimeSpan Moved(RunFile run, RandomRun progress, double cost)
    {
        var before = PlanForecast
            .Make(run, progress.State, progress.Remaining)
            .OfType<ProcessStep>()
            .GroupBy(step => (step.Part, step.Device, step.Program))
            .ToDictionary(steps => steps.Key, steps => steps.First().Start);
        return Update(run, progress, cost).Steps
            .OfType<ProcessStep>()
            .Where(step => before.ContainsKey((step.Part, step.Device, step.Program)))
            .Aggregate(TimeSpan.Zero, (sum, step) =>
                sum + (step.Start - before[(step.Part, step.Device, step.Program)]).Duration());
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
            // The factory must also have a place for the parts that arrive later.
            RunFile complete = run with { Parts = [.. run.Parts.Select(part => part with { Arrival = null })] };
            if (planner.MakePlan(run) is not PlanningResult.Found first
                || planner.MakePlan(complete) is not PlanningResult.Found)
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
