using System.Diagnostics;
using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

[Collection(SpeedTestGroup.Name)]
public sealed class PlanUpdaterTests
{

    private readonly CpSatOptimizer _optimizer = new(
        SearchLimits.ForNewPlan(42), TimeProvider.System, NullLogger<CpSatOptimizer>.Instance);

    /// <summary>The earlier plan with the change in it must also be correct without a search.</summary>
    [Fact]
    public void Random_changes_get_plans_that_obey_the_rules()
    {
        (int found, int total, _) = UpdateRandomPlans(
            UpdaterWith(new NoOptimizer()),
            new RandomFactory(20261228),
            runs: 400,
            maxParts: 8);

        // In a few factories, an area has only one waiting place, and a part that ends there blocks it.
        Assert.InRange(total, 800, 2000);
        Assert.InRange(found, 0.99 * total, total);
    }

    [Fact]
    public void Random_changes_get_better_plans_that_obey_the_rules()
    {
        (int found, int total, int better) = UpdateRandomPlans(
            UpdaterWith(_optimizer),
            new RandomFactory(20261229),
            runs: 30,
            maxParts: 8);

        Assert.InRange(found, 0.95 * total, total);
        // The start is already the best plan for some of these small runs.
        Assert.InRange(better, 0.1 * total, total);
    }

    [Fact]
    public void A_new_plan_for_twelve_parts_is_ready_before_the_speed_limit()
    {
        RunFile run = Assert.IsType<Checked<RunFile>.Valid>(
            RunFileReader.Read(Example.RunFileWithTwelvePartsPath)).Value;
        PlanUpdater updater = UpdaterWith(_optimizer);
        PlanningResult.Found first =
            Assert.IsType<PlanningResult.Found>(new Planner(new NoOptimizer()).MakePlan(run));
        RandomRun progress = new(run, first.Best.Steps, seed: 1);
        for (int change = 0; change < 20; change++)
        {
            progress.GoTo(progress.Now + TimeSpan.FromMinutes(3));
            var watch = Stopwatch.StartNew();

            PlanningResult result = updater.UpdatePlan(
                run,
                progress.State,
                progress.Remaining,
                progress.NextNumber,
                PlanKeeper.TimeForSearch);

            Assert.InRange(watch.Elapsed, TimeSpan.Zero, PlanKeeper.TimeForPlan);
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

        PlanningResult result = UpdaterWith(new NoOptimizer())
            .UpdatePlan(run, state, [], firstNumber: 1);

        MoveStep first = Assert.IsType<PlanningResult.Found>(result).Best.Steps.OfType<MoveStep>().First();
        Assert.Equal(("B1", "cnc-1", "rack-1"), (first.Part, first.From, first.To));
    }

    /// <summary>The search and all other work must be complete before the devices wait for a plan.
    /// </summary>
    [Fact]
    public void The_search_gets_only_the_time_that_the_planner_did_not_use()
    {
        FakeTimeProvider time = new() { AutoAdvanceAmount = TimeSpan.FromSeconds(0.4) };
        WatchedOptimizer optimizer = new();
        RunFile run = Example.Run();

        _ = new PlanUpdater(optimizer, PlanUpdater.StandardCost, time)
            .UpdatePlan(
                run, FactoryState.AtStart(run), [], firstNumber: 1, timeLimit: TimeSpan.FromSeconds(1.6));

        Assert.InRange(
            Assert.NotNull(optimizer.TimeLeft), TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(1.2));
    }

    private static PlanUpdater UpdaterWith(IScheduleOptimizer optimizer) =>
        new(optimizer, PlanUpdater.StandardCost, TimeProvider.System);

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
        Planner planner = new(new NoOptimizer());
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
                cost,
                TimeProvider.System)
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

    /// <summary>Makes new plans for random runs. Returns how many plans there are, how many changes, and how
    /// many plans are better than without a search.</summary>
    private static (int Found, int Total, int Better) UpdateRandomPlans(
        PlanUpdater updater, RandomFactory factories, int runs, int maxParts)
    {
        Planner planner = new(new NoOptimizer());
        Random random = new(1);
        (int found, int total, int better) = (0, 0, 0);
        PlanUpdater withoutSearch = UpdaterWith(new NoOptimizer());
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
                PlanningResult.Found start = Assert.IsType<PlanningResult.Found>(withoutSearch.UpdatePlan(
                    run, progress.State, progress.Remaining, progress.NextNumber));
                better += plan.Best.Quality.IsBetterThan(start.Best.Quality) ? 1 : 0;
                progress.Use(plan.Best.Steps, progress.Now);
            }
        }

        return (found, total, better);
    }
}
