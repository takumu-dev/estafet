using System.Diagnostics;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

/// <summary>The plans of the solver. The planner checks each of them with the rules of the factory.
/// </summary>
public sealed class CpSatOptimizerTests
{
    /// <summary>The user waits for the first plan, so it must be ready before this time.</summary>
    private static readonly TimeSpan _speedLimit = TimeSpan.FromSeconds(20);

    private static readonly SearchLimits _limits =
        new(Seed: 1, ProofWork: 2, ImprovementWork: 6, TimeSpan.FromSeconds(16));

    [Fact]
    public void Twelve_parts_get_the_shortest_plan_before_the_speed_limit()
    {
        PlanningResult.Found plan = PlanInTime(TwelveParts());

        // The wash machine works without a pause. This time is also the result of a calculation by hand.
        Assert.Equal(new PlanQuality(0, 0, TimeSpan.FromSeconds(3810.5)), plan.Best.Quality);
        Assert.True(plan.Best.Quality.IsBetterThan(plan.SimpleRule.Quality));
    }

    [Fact]
    public void Twenty_four_parts_get_a_better_plan_than_the_simple_rule_before_the_speed_limit()
    {
        PlanningResult.Found plan = PlanInTime(WithTwoTimesTheParts(TwelveParts()));

        Assert.Equal((0, 0), (plan.Best.Quality.Rejected, plan.Best.Quality.Late));
        Assert.True(plan.Best.Quality.TotalTime < 0.9 * plan.SimpleRule.Quality.TotalTime);
    }

    [Fact]
    public void The_same_run_gives_the_same_plan()
    {
        RunFile run = TwelveParts();

        Assert.Equal(Plan(run).Best.Steps, Plan(run).Best.Steps);
    }

    /// <summary>The start plan does the parts one after the other, and it needs hours.</summary>
    [Fact]
    public void A_different_complete_plan_can_be_the_start()
    {
        PlanningProblem problem = ProblemOf(TwelveParts());
        Schedule slow = FollowRule(problem, partsInProcess: 1);

        Schedule better = new CpSatOptimizer(_limits, TimeProvider.System).Improve(problem, slow);

        Assert.True(TimeOf(problem, better) < 0.6 * TimeOf(problem, slow));
    }

    [Fact]
    public void Fewer_late_parts_are_more_important_than_a_short_plan()
    {
        PlanningProblem problem = ProblemOf(TwelveParts());
        Schedule late = FollowRule(problem, partsInProcess: 11);
        PlanQuality before = QualityOf(problem, late);

        PlanQuality after = QualityOf(
            problem, new CpSatOptimizer(_limits, TimeProvider.System).Improve(problem, late));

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

    /// <summary>The first machine is free for the next part, while the part waits for the second one.
    /// </summary>
    [Fact]
    public void A_part_waits_in_the_rack_between_two_machines()
    {
        RunFile run = Example.Run(parts: 2, places: 2);
        Part part = run.Parts[0];
        run = run with
        {
            Machines = [.. run.Machines, run.Machines[0] with { Name = "scale-1", Type = "scale" }],
            Places = [.. run.Places, Example.Place("scale-1", "inspection", PlaceType.Machine)],
            Programs =
            [
                new ProcessProgram("inspection", 1, TimeSpan.FromSeconds(100)),
                new ProcessProgram("scale", 1, TimeSpan.FromSeconds(300)),
            ],
            TimeLimits =
            [
                new TimeLimit("inspection", "scale", TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(10)),
            ],
            // The second part uses the first machine two times, before and after the second machine.
            Parts =
            [
                part with { Steps = [new RouteStep("inspection", 1), new RouteStep("scale", 1)] },
                run.Parts[1] with
                {
                    Steps =
                    [
                        new RouteStep("inspection", 1),
                        new RouteStep("scale", 1),
                        new RouteStep("inspection", 1),
                    ],
                },
            ],
        };

        PlanningResult.Found plan = Plan(run);

        Assert.Contains(plan.Best.Steps.OfType<MoveStep>(), step =>
            step.From == "inspection-1" && step.To!.StartsWith("waiting", StringComparison.Ordinal)
            && plan.Best.Steps.OfType<MoveStep>().Any(
                next => next.Part == step.Part && next.From == step.To && next.To == "scale-1"));
        Assert.Equal(0, plan.Best.Quality.Late);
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
        PlanningResult.Found plan = Plan(run);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, _speedLimit);
        return plan;
    }

    private static PlanningResult.Found Plan(RunFile run, SearchLimits? limits = null)
    {
        PlanningResult.Found plan = Assert.IsType<PlanningResult.Found>(
            new Planner(new CpSatOptimizer(limits ?? _limits, TimeProvider.System)).MakePlan(run));
        // Without a problem, the plan of the solver obeys all rules.
        Assert.Null(plan.Problem);
        return plan;
    }

    private static PlanningProblem ProblemOf(RunFile run) =>
        Assert.IsType<Checked<PlanningProblem>.Valid>(RouteFinder.Find(run, run.Parts)).Value;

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
            problem.Run, problem.Run.Parts, StepWriter.Write(problem, schedule))).Value;
}
