using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

/// <summary>The plans of the simple rule. The optimizer has its own tests.</summary>
public sealed class PlannerTests
{
    private static readonly Planner _planner = new(new NoOptimizer());
    private static readonly TimeSpan _extraWait = TimeSpan.FromSeconds(150);

    [Fact]
    public void One_part_goes_to_the_inspection_machine_and_back()
    {
        PlanningResult.Found plan = Plan(Example.Run());

        Assert.Equal(
            [
                new MoveStep(1, "B1", "arm-2", Seconds(0), Seconds(17), "waiting-1", "inspection-1"),
                new ProcessStep(2, "B1", "inspection-1", Seconds(17), Seconds(37), 1),
                new MoveStep(3, "B1", "arm-2", Seconds(37), Seconds(54), "inspection-1", "waiting-1"),
            ],
            plan.Best.Steps);
        Assert.Equal(new PlanQuality(0, 0, Seconds(54)), plan.Best.Quality);
    }

    [Fact]
    public void A_part_stays_in_the_machine_for_the_next_step_on_the_same_machine()
    {
        PlanningResult.Found plan = Plan(Example.Run(stepsPerPart: 2));

        Assert.Equal(
            ["MoveStep", "ProcessStep", "ProcessStep", "MoveStep"],
            plan.Best.Steps.Select(step => step.GetType().Name));
    }

    [Fact]
    public void A_part_goes_only_to_a_machine_that_accepts_its_type()
    {
        RunFile run = Example.Run();
        Machine machine = run.Machines[0];
        run = run with
        {
            Machines = [machine with { AcceptedTypes = ["A"] }, machine with { Name = "inspection-2" }],
            Places = [.. run.Places, Example.Place("inspection-2", "inspection", PlaceType.Machine)],
        };

        ProcessStep step = Assert.Single(Plan(run).Best.Steps.OfType<ProcessStep>());

        Assert.Equal("inspection-2", step.Device);
    }

    [Fact]
    public void A_run_with_an_arm_that_does_not_accept_the_part_has_no_plan()
    {
        RunFile run = Example.Run();

        Assert.Equal(
            "No arm can take the part B1 from the place waiting-1.",
            ReasonOfNoPlan(run with { Arms = [run.Arms[0] with { AcceptedTypes = ["A"] }] }));
    }

    [Fact]
    public void A_vehicle_takes_a_part_to_the_area_that_has_the_next_machine()
    {
        Assert.Equal(
            [
                // The vehicle is in the area at the start, so it comes to its dock immediately.
                Transport(1, TransportTask.BringVehicle, 0, 0),
                new MoveStep(2, "B1", "arm-1", Seconds(0), Seconds(17), "rack-1", "cnc-1"),
                new ProcessStep(3, "B1", "cnc-1", Seconds(17), Seconds(47), 1),
                new MoveStep(4, "B1", "arm-1", Seconds(47), Seconds(64), "cnc-1", null),
                Transport(5, TransportTask.Drive, 64, 84),
                new MoveStep(6, "B1", "arm-2", Seconds(84), Seconds(101), null, "inspection-1"),
                Transport(7, TransportTask.ReleaseVehicle, 101, 101),
                new ProcessStep(8, "B1", "inspection-1", Seconds(101), Seconds(121), 1),
                new MoveStep(
                    9, "B1", "arm-2", Seconds(121), Seconds(138), "inspection-1", "waiting-1"),
            ],
            Plan(Example.RunInTwoAreas()).Best.Steps);

        static TransportStep Transport(int number, TransportTask task, int start, int end) => new(
            number, "B1", "fleet-1", Seconds(start), Seconds(end), task, "machining", "inspection",
            "vehicle-1");
    }

    [Fact]
    public void A_part_goes_out_of_its_cell_and_back_into_the_nearest_free_one()
    {
        // The transfer places are in front of the columns 1 and 3, at the height of the row 1.
        RunFile run = Example.RunWithStorage(Example.Run(), 2, 4, "inspection");
        run = run with { Parts = [run.Parts[0] with { Start = "inspection-2-4" }] };

        Assert.Equal(
            [
                new StorageStep(
                    1, "B1", "robot-inspection", Seconds(0), Seconds(12), "inspection-2-4",
                    "inspection-out", StorageTask.Retrieve, Row: 2, Column: 4),
                new MoveStep(
                    2, "B1", "arm-2", Seconds(12), Seconds(29), "inspection-out", "inspection-1"),
                new ProcessStep(3, "B1", "inspection-1", Seconds(29), Seconds(49), 1),
                new MoveStep(
                    4, "B1", "arm-2", Seconds(49), Seconds(66), "inspection-1", "inspection-in"),
                new StorageStep(
                    5, "B1", "robot-inspection", Seconds(66), Seconds(78), "inspection-in",
                    "inspection-1-2", StorageTask.Store, Row: 1, Column: 2),
            ],
            Plan(run).Best.Steps);
    }

    [Fact]
    public void The_nearest_cell_is_at_the_height_of_the_transfer_places()
    {
        RunFile run = Example.RunWithStorage(Example.Run(), 3, 3, "inspection");
        run = run with
        {
            Places =
            [
                .. run.Places.Select(place =>
                    place.Type is PlaceType.Transfer ? place with { Z = 0.8 } : place),
            ],
        };

        StorageStep store = Plan(run).Best.Steps.OfType<StorageStep>().Last();

        Assert.Equal((2, 2), (store.Row, store.Column));
    }

    [Fact]
    public void A_part_cannot_go_to_a_rack_in_a_different_area_without_a_vehicle()
    {
        RunFile run = Example.RunWithStorage(
            Example.RunInTwoAreas() with { Fleet = null }, 1, 2, "machining");

        Assert.Equal(
            "There is no free place for the part B1.",
            ReasonOfNoPlan(run with
            {
                Parts =
                [
                    run.Parts[0] with
                    {
                        Start = "waiting-1", Steps = [new RouteStep("inspection", 1)],
                    },
                ],
            }));
    }

    [Fact]
    public void A_full_cell_is_not_free()
    {
        RunFile run = Example.RunWithStorage(Example.Run(parts: 2), 1, 3, "inspection");
        run = run with
        {
            // The second part is at its end from the start.
            Parts = [run.Parts[0], run.Parts[1] with { Steps = [] }],
        };

        // The first part leaves the column 1, which is then as near as the column 3.
        StorageStep store = Plan(run).Best.Steps.OfType<StorageStep>()
            .First(step => step.Task is StorageTask.Store);

        Assert.Equal((1, 1), (store.Row, store.Column));
    }

    [Fact]
    public void A_vehicle_takes_a_part_to_an_area_with_a_rack()
    {
        RunFile run = Example.RunInTwoAreas();
        run = Example.RunWithStorage(run, 1, 2, "machining") with
        {
            Parts = [run.Parts[0] with { EndType = PlaceType.Storage }],
        };

        StorageStep store = Assert.Single(Plan(run).Best.Steps.OfType<StorageStep>());

        Assert.Equal("robot-machining", store.Device);
        Assert.Equal(
            2,
            Plan(run).Best.Steps.Count(step => step is TransportStep { Task: TransportTask.Drive }));
    }

    [Fact]
    public void A_vehicle_takes_a_part_to_the_bay()
    {
        RunFile run = RunWithBay(places: 1);

        PlanningResult.Found plan = Plan(run);

        Assert.Equal("bay-1", plan.Best.Steps.OfType<MoveStep>().Last().To);
        Assert.Equal(2, plan.Best.Steps.Count(step => step is TransportStep { Task: TransportTask.Drive }));
    }

    [Fact]
    public void A_part_can_leave_the_bay_and_come_back()
    {
        RunFile run = RunWithBay(places: 1);
        run = run with { Parts = [run.Parts[0] with { Start = "bay-1" }] };

        MoveStep[] moves = [.. Plan(run).Best.Steps.OfType<MoveStep>()];

        Assert.Equal(("bay-1", "bay-1"), (moves[0].From, moves[^1].To));
    }

    [Fact]
    public void A_part_cannot_go_to_a_bay_without_a_vehicle_or_an_arm_that_accepts_it()
    {
        RunFile run = RunWithBay(places: 1);
        Part part = run.Parts[0] with
        {
            Start = "waiting-1",
            Steps = [new RouteStep("inspection", 1)],
        };
        run = run with { Parts = [part] };

        _ = Plan(run);
        Assert.Equal(
            "There is no free place for the part B1.",
            ReasonOfNoPlan(run with { Fleet = null }));
        Assert.Equal(
            "There is no free place for the part B1.",
            ReasonOfNoPlan(run with
            {
                Arms = [run.Arms[0], run.Arms[1] with { AcceptedTypes = ["A"] }],
            }));
    }

    [Fact]
    public void A_full_bay_has_no_place_for_a_part() => Assert.Equal(
        "There is no free place for the part B2.", ReasonOfNoPlan(RunWithBay(places: 1, parts: 2)));

    [Fact]
    public void A_part_that_ends_in_a_waiting_place_stays_in_the_area_of_its_last_step()
    {
        RunFile run = Example.RunInTwoAreas();

        Assert.Equal(
            "There is no free place for the part B1.",
            ReasonOfNoPlan(run with
            {
                Places = [.. run.Places.Where(place => place.Name != "waiting-1")],
            }));
    }

    [Fact]
    public void A_run_without_a_storage_robot_for_the_part_has_no_plan()
    {
        RunFile run = Example.RunWithStorage(Example.Run(), 1, 2, "inspection");
        StorageRobot robot = run.StorageRobots[0] with { AcceptedTypes = ["A"] };

        Assert.Equal(
            "No storage robot can take the part B1 from the place inspection-1-1.",
            ReasonOfNoPlan(run with { StorageRobots = [robot] }));
        Assert.Equal(
            "There is no free place for the part B1.",
            ReasonOfNoPlan(run with
            {
                StorageRobots = [robot],
                Parts = [run.Parts[0] with { Start = "waiting-1" }],
            }));
    }

    [Fact]
    public void A_vehicle_that_comes_from_the_other_area_needs_the_time_of_a_trip()
    {
        PlanningResult.Found plan = Plan(Example.RunInTwoAreas(parts: 2, vehicles: 1));

        Assert.Equal(
            [Seconds(0), Seconds(25)],
            plan.Best.Steps.OfType<TransportStep>()
                .Where(step => step.Task is TransportTask.BringVehicle)
                .Select(step => step.End - step.Start));
    }

    [Fact]
    public void A_part_stays_in_its_area_when_the_machine_is_there()
    {
        RunFile run = Example.RunInTwoAreas();
        run = run with
        {
            Machines = [.. run.Machines, run.Machines[0] with { Name = "eye-2", Area = "machining" }],
            Places = [.. run.Places, Example.Place("eye-2", "machining", PlaceType.Machine)],
        };

        Assert.DoesNotContain(Plan(run).Best.Steps, step => step is TransportStep);
    }

    [Fact]
    public void A_part_goes_only_to_an_area_with_an_arm_that_accepts_it()
    {
        RunFile run = Example.RunInTwoAreas();

        Assert.Equal(
            "No machine can do the step inspection 1 of the part B1.",
            ReasonOfNoPlan(run with
            {
                Arms = [run.Arms[0] with { AcceptedTypes = ["A"] }, run.Arms[1]],
            }));
    }

    [Fact]
    public void A_part_cannot_leave_its_area_without_vehicles() => Assert.Equal(
        "No machine can do the step inspection 1 of the part B1.",
        ReasonOfNoPlan(Example.RunInTwoAreas() with { Fleet = null }));

    [Fact]
    public void A_transport_without_a_planned_time_has_no_plan()
    {
        RunFile run = Example.RunInTwoAreas();

        Assert.Equal(
            "No vehicle can take the part B1 from the area machining to the area inspection.",
            ReasonOfNoPlan(run with { Fleet = run.Fleet! with { PlannedTransports = [] } }));
    }

    [Fact]
    public void A_run_without_a_correct_machine_has_no_plan()
    {
        RunFile run = Example.Run() with { Machines = [] };

        Assert.Equal(
            "No machine can do the step inspection 1 of the part B1.", ReasonOfNoPlan(run));
    }

    [Fact]
    public void A_run_without_an_arm_has_no_plan() => Assert.Equal(
        "No arm can take the part B1 from the place waiting-1.",
        ReasonOfNoPlan(Example.Run() with { Arms = [] }));

    [Fact]
    public void A_run_without_a_time_for_the_program_has_no_plan() => Assert.Equal(
        "No machine can do the step inspection 1 of the part B1.",
        ReasonOfNoPlan(Example.Run() with { Programs = [] }));

    /// <summary>The planner does not use a plan of the rule that has a problem. Thus this test looks at
    /// each plan of the rule.</summary>
    [Fact]
    public void Random_factories_get_plans_that_obey_the_rules()
    {
        RandomFactory factories = new(20261226);
        int possible = 0;
        int found = 0;
        for (int number = 0; number < 500; number++)
        {
            RunFile run = factories.Next(maxParts: 12);
            if (RouteFinder.Find(run, FactoryState.AtStart(run))
                is not Checked<PlanningProblem>.Valid(PlanningProblem problem))
            {
                continue;
            }

            possible++;
            found += _planner.MakePlan(run) is PlanningResult.Found ? 1 : 0;
            foreach (int parts in Enumerable.Range(1, run.Parts.Count))
            {
                if (FirstComeFirstServed.MakeSchedule(problem, new RuleSettings(parts, _extraWait))
                    is Schedule schedule)
                {
                    _ = Assert.IsType<Checked<PlanQuality>.Valid>(
                        PlanCheck.Check(run, FactoryState.AtStart(run), StepWriter.Write(problem, schedule)));
                }
            }
        }

        // In a few factories, the parts block each other in all sequences that the planner tries.
        Assert.InRange(possible, 200, 500);
        Assert.InRange(found, 0.97 * possible, possible);
    }

    /// <summary>The first part ends in the only waiting place. Thus the second part, which goes through
    /// the area, must be first.</summary>
    [Fact]
    public void Parts_that_block_each_other_get_a_different_sequence()
    {
        RunFile run = Example.RunWithStorage(Example.Run(parts: 2, places: 1), 1, 4, "inspection");
        run = run with { Parts = [run.Parts[0] with { EndType = PlaceType.Waiting }, run.Parts[1]] };

        IReadOnlyList<PlannedStep> steps = Plan(run).Best.Steps;

        Assert.Equal(["B2", "B1"], steps.OfType<ProcessStep>().Select(step => step.Part));
    }

    [Fact]
    public void A_wrong_plan_of_the_optimizer_is_not_used()
    {
        RunFile run = Example.Run();

        PlanningResult.Found plan = Assert.IsType<PlanningResult.Found>(
            new Planner(new WrongOptimizer()).MakePlan(run));

        Assert.Equal(Plan(run).Best.Steps, plan.Best.Steps);
        Assert.Equal("The part B1 does two steps at the same time.", plan.Error);
    }

    /// <summary>All parts of this wrong plan come back before a waiting place is free.</summary>
    [Fact]
    public void A_wrong_plan_with_too_few_places_is_not_used()
    {
        RunFile run = Example.Run(parts: 3, places: 3);

        PlanningResult.Found plan = Assert.IsType<PlanningResult.Found>(
            new Planner(new WrongOptimizer()).MakePlan(run));

        Assert.Equal(Plan(run).Best.Steps, plan.Best.Steps);
        Assert.NotNull(plan.Error);
    }

    [Fact]
    public void Without_a_search_the_run_uses_the_start_plan()
    {
        RunFile run = Example.Run();

        PlanningResult.Found plan = Assert.IsType<PlanningResult.Found>(
            new Planner(new BrokenOptimizer()).MakePlan(run));

        Assert.Equal(Plan(run).Best.Steps, plan.Best.Steps);
        Assert.Equal("The search is not possible.", plan.Error);
    }

    [Fact]
    public void A_worse_plan_of_the_optimizer_is_not_used()
    {
        RunFile run = Example.Run();

        PlanningResult.Found plan = Assert.IsType<PlanningResult.Found>(
            new Planner(new SlowOptimizer()).MakePlan(run));

        Assert.Equal(Plan(run).Best.Steps, plan.Best.Steps);
        Assert.Null(plan.Error);
    }

    /// <summary>The last step of each part is in one area, and the bay is in the other one.</summary>
    private static RunFile RunWithBay(int places, int parts = 1)
    {
        RunFile run = Example.RunInTwoAreas(parts);
        return run with
        {
            Places =
            [
                .. run.Places,
                .. Enumerable.Range(1, places).Select(
                    number => Example.Place($"bay-{number}", "machining", PlaceType.Bay)),
            ],
            Parts = [.. run.Parts.Select(part => part with { EndType = PlaceType.Bay })],
        };
    }

    private static TimeSpan Seconds(int seconds) => TimeSpan.FromSeconds(seconds);

    private static PlanningResult.Found Plan(RunFile run) => Assert.IsType<PlanningResult.Found>(
        _planner.MakePlan(run));

    private static string ReasonOfNoPlan(RunFile run) => Assert.IsType<PlanningResult.NotPossible>(
        _planner.MakePlan(run)).Reason;
}
