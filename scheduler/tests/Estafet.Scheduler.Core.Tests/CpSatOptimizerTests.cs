using System.Diagnostics;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using static System.StringComparison;

namespace Estafet.Scheduler.Tests;

/// <summary>The plans of the solver. The planner checks each of them with the rules of the factory.
/// </summary>
[Collection(SpeedTestGroup.Name)]
public sealed class CpSatOptimizerTests
{
    /// <summary>The user waits for the first plan, so it must be ready before this time.</summary>
    private static readonly TimeSpan _speedLimit = TimeSpan.FromSeconds(20);

    private static readonly SearchLimits _realLimits = SearchLimits.ForFirstPlan(seed: 1);

    /// <summary>The result of a test does not depend on the speed of the computer.</summary>
    private static readonly SearchLimits _limits = _realLimits with
    {
        TimeLimit = TimeSpan.FromMinutes(10),
    };

    [Fact]
    public void Twelve_parts_get_the_shortest_plan_before_the_speed_limit()
    {
        PlanningResult.Found plan = PlanInTime(TwelveParts());

        // The wash machine works without a pause. This time is also the result of a calculation by hand.
        Assert.Equal(new PlanQuality(0, 0, TimeSpan.FromSeconds(3810.5)), plan.Best.Quality);
        Assert.True(plan.Best.Quality.IsBetterThan(plan.SimpleRule!.Quality));
    }

    [Fact]
    public void Twenty_four_parts_get_a_better_plan_than_the_simple_rule_before_the_speed_limit()
    {
        PlanningResult.Found plan = PlanInTime(WithTwoTimesTheParts(TwelveParts()));

        Assert.Equal((0, 0), (plan.Best.Quality.Rejected, plan.Best.Quality.Late));
        Assert.True(plan.Best.Quality.TotalTime < 0.9 * plan.SimpleRule!.Quality.TotalTime);
    }

    /// <summary>With less work for the proof, the search with many threads makes the plan.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(0.001)]
    public void The_same_run_gives_the_same_plan(double proofWork)
    {
        RunFile run = TwelveParts();
        SearchLimits limits = _limits with { ProofWork = proofWork, ImprovementWork = 1 };

        Assert.Equal(Plan(run, limits).Best.Steps, Plan(run, limits).Best.Steps);
    }

    /// <summary>A search that the time stops depends on the speed of the computer.</summary>
    [Theory]
    [InlineData(0.2, 1)]
    [InlineData(600, 0)]
    public void Only_a_search_that_the_time_stops_gives_a_warning(double seconds, int warnings)
    {
        PlanningProblem problem = ProblemOf(TwelveParts());
        SearchLimits limits = new(1, 0.1, 0.1, TimeSpan.FromSeconds(seconds));
        FakeLogger<CpSatOptimizer> logger = new();

        _ = new CpSatOptimizer(limits, TimeProvider.System, logger)
            .Improve(problem, FollowRule(problem, partsInProcess: 1));

        Assert.Equal(warnings, logger.Messages.Count);
    }

    /// <summary>The solver stops a little before its time limit, and not always at the same time.
    /// </summary>
    [Theory]
    [InlineData(10_000, 1.6, true)]
    [InlineData(0.1, 600, false)]
    public void Each_search_says_if_the_time_stopped_it(double work, double seconds, bool isStopped)
    {
        PlanningProblem problem = ProblemOf(TwelveParts());
        Schedule start = FollowRule(problem, partsInProcess: 1);
        for (int seed = 1; seed <= 8; seed++)
        {
            SearchLimits limits = SearchLimits.ForNewPlan(seed) with
            {
                ImprovementWork = work,
                TimeLimit = TimeSpan.FromSeconds(seconds),
            };

            SearchResult result = Assert.IsType<Checked<SearchResult>.Valid>(
                Optimizer(limits, TimeProvider.System).Improve(problem, start)).Value;

            Assert.True(
                result.StoppedByTime == isStopped, $"The search with the seed {seed} says it wrong.");
        }
    }

    [Fact]
    public void The_search_obeys_a_shorter_time_limit_of_the_planner()
    {
        PlanningProblem problem = ProblemOf(TwelveParts());
        Schedule start = FollowRule(problem, partsInProcess: 1);
        var limits = SearchLimits.ForNewPlan(1);

        SearchResult result = Assert.IsType<Checked<SearchResult>.Valid>(
            Optimizer(limits, TimeProvider.System)
                .Improve(problem, start, timeLeft: TimeSpan.Zero)).Value;

        Assert.Equal(new SearchResult(start, StoppedByTime: true), result);
    }

    [Fact]
    public void Without_time_for_the_search_the_start_plan_stays()
    {
        PlanningProblem problem = ProblemOf(TwelveParts());
        Schedule start = FollowRule(problem, partsInProcess: 1);
        FakeTimeProvider time = new() { AutoAdvanceAmount = _realLimits.TimeLimit };

        FakeLogger<CpSatOptimizer> logger = new();

        Checked<SearchResult> result = new CpSatOptimizer(_realLimits, time, logger).Improve(problem, start);

        Assert.Same(start, Assert.IsType<Checked<SearchResult>.Valid>(result).Value.Schedule);
        Assert.Contains("because the computer is slow", Assert.Single(logger.Messages), Ordinal);
    }

    /// <summary>The second search has no time to find something itself.</summary>
    [Fact]
    public void The_second_search_starts_with_the_result_of_the_first_one()
    {
        PlanningProblem problem = ProblemOf(TwelveParts());
        Schedule start = FollowRule(problem, partsInProcess: 1);

        Schedule better = Improve(
            problem, start, _limits with { ProofWork = 0.3, ImprovementWork = 0.000001 });

        Assert.True(TimeOf(problem, better) < TimeOf(problem, start));
    }

    /// <summary>The start plan does the parts one after the other, and it needs hours.</summary>
    [Fact]
    public void A_different_complete_plan_can_be_the_start()
    {
        PlanningProblem problem = ProblemOf(TwelveParts());
        Schedule slow = FollowRule(problem, partsInProcess: 1);

        Schedule better = Improve(problem, slow);

        Assert.True(TimeOf(problem, better) < 0.6 * TimeOf(problem, slow));
    }

    [Fact]
    public void Fewer_late_parts_are_more_important_than_a_short_plan()
    {
        PlanningProblem problem = ProblemOf(TwelveParts());
        Schedule late = FollowRule(problem, partsInProcess: 11);
        PlanQuality before = QualityOf(problem, late);

        PlanQuality after = QualityOf(problem, Improve(problem, late));

        Assert.Equal((4, 7), (before.Rejected, before.Late));
        Assert.Equal((0, 0), (after.Rejected, after.Late));
    }

    [Fact]
    public void A_part_goes_to_the_machine_that_accepts_it_and_the_other_machine_works_too()
    {
        RunFile run = TwelveParts();
        Machine wash = run.Machines.Single(machine => machine.Type == "wash");
        run = run with
        {
            Machines =
            [
                .. run.Machines.Where(machine => machine != wash),
                wash with { AcceptedTypes = ["A", "B"] },
                wash with { Name = "wash-2", AcceptedTypes = ["C"] },
            ],
            Places = [.. run.Places, Example.Place("wash-2", wash.Area, PlaceType.Machine)],
        };

        PlanningResult.Found plan = Plan(run);

        var types = run.Parts.ToDictionary(part => part.Name, part => part.Type);
        ILookup<string, string> washed = plan.Best.Steps.OfType<ProcessStep>()
            .ToLookup(step => step.Device, step => types[step.Part]);
        Assert.Equal(["A", "B"], washed["wash-1"].Distinct().Order());
        Assert.Equal(["C"], washed["wash-2"].Distinct());
        Assert.True(plan.Best.Quality.TotalTime < TimeSpan.FromSeconds(3810.5));
    }

    [Fact]
    public void The_solver_selects_between_two_equal_machines()
    {
        RunFile run = Example.Run(parts: 4, places: 4);
        run = run with
        {
            Machines = [run.Machines[0], run.Machines[0] with { Name = "inspection-2" }],
            Places = [.. run.Places, Example.Place("inspection-2", "inspection", PlaceType.Machine)],
            Programs = [new ProcessProgram("inspection", 1, TimeSpan.FromSeconds(100))],
        };

        PlanningResult.Found plan = Plan(run);

        Assert.Equal(
            [2, 2],
            plan.Best.Steps.OfType<ProcessStep>()
                .GroupBy(step => step.Device)
                .Select(group => group.Count()));
    }

    /// <summary>The CNC machine is free for the next part, while the part waits for the wash machine.
    /// </summary>
    [Fact]
    public void A_part_waits_in_the_rack_between_two_machines()
    {
        RunFile run = Example.Run(parts: 2, places: 2);
        Part part = run.Parts[0];
        run = run with
        {
            Machines =
            [
                run.Machines[0] with { Name = "cnc-1", Type = "cnc" },
                run.Machines[0] with { Name = "wash-1", Type = "wash" },
            ],
            Places =
            [
                .. run.Places,
                Example.Place("cnc-1", "inspection", PlaceType.Machine),
                Example.Place("wash-1", "inspection", PlaceType.Machine),
            ],
            Programs =
            [
                new ProcessProgram("cnc", 1, TimeSpan.FromSeconds(100)),
                new ProcessProgram("wash", 1, TimeSpan.FromSeconds(300)),
            ],
            TimeLimits =
            [
                new TimeLimit("cnc", "wash", TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(10)),
            ],
            // The second part is in the CNC machine two times, before and after the wash.
            Parts =
            [
                part with { Steps = [new RouteStep("cnc", 1), new RouteStep("wash", 1)] },
                run.Parts[1] with
                {
                    Steps =
                    [
                        new RouteStep("cnc", 1),
                        new RouteStep("wash", 1),
                        new RouteStep("cnc", 1),
                    ],
                },
            ],
        };

        PlanningResult.Found plan = Plan(run);

        Assert.Contains(plan.Best.Steps.OfType<MoveStep>(), step =>
            step.From == "cnc-1" && step.To!.StartsWith("waiting", StringComparison.Ordinal)
            && plan.Best.Steps.OfType<MoveStep>().Any(
                next => next.Part == step.Part && next.From == step.To && next.To == "wash-1"));
        Assert.Equal(0, plan.Best.Quality.Late);
    }

    /// <summary>The last machine is slow, so the parts must wait before the first process. But the last
    /// part needs the first machine for a long time, so a solver with an error does the others too early.
    /// </summary>
    /// <summary>The planner uses full tenths of a second, but a program can end between them.</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(20.04)]
    public void Two_time_limits_can_come_one_after_the_other(double washSeconds)
    {
        RunFile run = Example.Run(parts: 4, places: 4);
        string[] types = ["cnc", "wash", "inspection"];
        run = run with
        {
            Machines =
                [.. types.Select(type => run.Machines[0] with { Name = $"{type}-1", Type = type })],
            Places =
            [
                .. run.Places,
                Example.Place("cnc-1", "inspection", PlaceType.Machine),
                Example.Place("wash-1", "inspection", PlaceType.Machine),
            ],
            Programs =
            [
                new ProcessProgram("cnc", 1, TimeSpan.FromSeconds(100)),
                new ProcessProgram("cnc", 2, TimeSpan.FromSeconds(900)),
                new ProcessProgram("wash", 1, TimeSpan.FromSeconds(washSeconds)),
                new ProcessProgram("inspection", 1, TimeSpan.FromSeconds(300)),
            ],
            TimeLimits =
            [
                new TimeLimit("cnc", "wash", TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(600)),
                new TimeLimit("wash", "inspection", TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(600)),
            ],
            Parts =
            [
                .. run.Parts.SkipLast(1).Select(part => part with
                {
                    Steps = [.. types.Select(type => new RouteStep(type, 1))],
                }),
                run.Parts[^1] with { Steps = [new RouteStep("cnc", 2)] },
            ],
        };

        PlanQuality first = Assert.IsType<PlanningResult.Found>(
            new Planner(new NoOptimizer()).MakePlan(run)).Best.Quality;
        PlanQuality best = Plan(run).Best.Quality;

        Assert.Equal((0, 0), (first.Late, best.Late));
        Assert.True(best.IsBetterThan(first), $"{first} {best}");
    }

    [Fact]
    public void A_run_in_which_each_part_is_too_late_also_gets_a_plan()
    {
        RunFile run = Example.RunInTwoAreas(parts: 3) with
        {
            TimeLimits =
            [
                new TimeLimit("cnc", "inspection", TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20)),
            ],
        };

        PlanningResult.Found plan = Plan(run);

        Assert.Equal((3, 3), (plan.Best.Quality.Rejected, plan.Best.Quality.Late));
    }

    [Fact]
    public void Random_factories_get_plans_that_are_not_worse_than_the_first_plan()
    {
        RandomFactory factories = new(20261228);
        SearchLimits limits = _limits with { ProofWork = 0.05, ImprovementWork = 0.2 };
        int better = 0;
        for (int number = 0; number < 100; number++)
        {
            RunFile run = factories.Next(maxParts: 8);
            if (new Planner(new NoOptimizer()).MakePlan(run) is not PlanningResult.Found first)
            {
                continue;
            }

            PlanningResult.Found plan = Plan(run, limits);

            Assert.False(first.Best.Quality.IsBetterThan(plan.Best.Quality), $"Factory {number}");
            better += plan.Best.Quality.IsBetterThan(first.Best.Quality) ? 1 : 0;
        }

        Assert.True(better >= 20, $"Only {better} plans are better.");
    }

    private static RunFile TwelveParts() => Assert.IsType<Checked<RunFile>.Valid>(
        RunFileReader.Read(Example.RunFileWithTwelvePartsPath)).Value;

    /// <summary>Each part gets a second one of its type, with more places where it can start.</summary>
    private static RunFile WithTwoTimesTheParts(RunFile run)
    {
        Place bay = run.Places.First(place => place.Type is PlaceType.Bay);
        Place cell = run.Places.First(place => place.Type is PlaceType.Storage);
        StorageRobot robot = run.StorageRobots.Single();
        Place[] bays = [.. run.Parts.Select(part => bay with { Name = $"{part.Name}-bay" })];
        Place[] cells = [.. run.Parts.Select(part => cell with { Name = $"{part.Name}-cell" })];
        return run with
        {
            Places = [.. run.Places, .. bays, .. cells],
            StorageRobots =
            [
                robot with
                {
                    Cells =
                    [
                        .. robot.Cells,
                        .. cells.Select((place, index) => new Cell(place.Name, 9, index + 1)),
                    ],
                },
            ],
            Parts =
            [
                .. run.Parts,
                .. run.Parts.Select(part => part with
                {
                    Name = $"{part.Name}-2",
                    Start = run.Places.Single(place => place.Name == part.Start).Type is PlaceType.Storage
                        ? $"{part.Name}-cell"
                        : $"{part.Name}-bay",
                }),
            ],
        };
    }

    private static PlanningResult.Found PlanInTime(RunFile run)
    {
        var watch = Stopwatch.StartNew();
        PlanningResult.Found plan = Plan(run, _realLimits);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, _speedLimit);
        return plan;
    }

    private static PlanningResult.Found Plan(RunFile run, SearchLimits? limits = null)
    {
        PlanningResult.Found plan = Assert.IsType<PlanningResult.Found>(
            new Planner(Optimizer(limits ?? _limits, TimeProvider.System)).MakePlan(run));
        // Without an error, the plan of the solver obeys all rules.
        Assert.Null(plan.Error);
        return plan;
    }

    private static CpSatOptimizer Optimizer(SearchLimits limits, TimeProvider time) =>
        new(limits, time, NullLogger<CpSatOptimizer>.Instance);

    private static Schedule Improve(
        PlanningProblem problem,
        Schedule start,
        SearchLimits? limits = null,
        TimeProvider? time = null) => Assert.IsType<Checked<SearchResult>.Valid>(
            Optimizer(limits ?? _limits, time ?? TimeProvider.System).Improve(problem, start)).Value.Schedule;

    private static PlanningProblem ProblemOf(RunFile run) =>
        Assert.IsType<Checked<PlanningProblem>.Valid>(RouteFinder.Find(run, FactoryState.AtStart(run))).Value;

    private static Schedule FollowRule(PlanningProblem problem, int partsInProcess)
    {
        Schedule? schedule = FirstComeFirstServed.MakeSchedule(problem, new RuleSettings(partsInProcess));
        Assert.NotNull(schedule);
        return schedule;
    }

    private static TimeSpan TimeOf(PlanningProblem problem, Schedule schedule) =>
        QualityOf(problem, schedule).TotalTime;

    private static PlanQuality QualityOf(PlanningProblem problem, Schedule schedule) =>
        Assert.IsType<Checked<PlanQuality>.Valid>(PlanCheck.Check(
            problem.Run, problem.State, StepWriter.Write(problem, schedule))).Value;
}
