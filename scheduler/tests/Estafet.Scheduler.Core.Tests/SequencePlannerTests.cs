using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

public sealed class SequencePlannerTests
{
    [Fact]
    public void One_part_goes_to_the_inspection_machine_and_back()
    {
        PlanningResult result = SequencePlanner.MakePlan(Example.Run(), Seconds(5));

        PlanningResult.Found plan = Assert.IsType<PlanningResult.Found>(result);
        Assert.Equal(
            [
                new MoveStep(
                    1, "B1", "arm-2", Seconds(5), Seconds(22), "waiting-1", "inspection-1"),
                new ProcessStep(2, "B1", "inspection-1", Seconds(22), Seconds(42), 1),
                new MoveStep(
                    3, "B1", "arm-2", Seconds(42), Seconds(59), "inspection-1", "waiting-1"),
            ],
            plan.Steps);
    }

    [Fact]
    public void A_part_stays_in_the_machine_for_the_next_step_on_the_same_machine()
    {
        PlanningResult.Found plan = Plan(Example.Run(stepsPerPart: 2));

        Assert.Equal(
            ["MoveStep", "ProcessStep", "ProcessStep", "MoveStep"],
            plan.Steps.Select(step => step.GetType().Name));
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

        ProcessStep step = Assert.Single(Plan(run).Steps.OfType<ProcessStep>());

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
    public void Each_plan_obeys_the_rules_of_the_factory()
    {
        // The seed is constant, so a failure comes again in the next test run.
        Random random = new(20261226);
        for (int number = 0; number < 500; number++)
        {
            int parts = random.Next(1, 13);
            RunFile run = Example.Run(parts, parts + random.Next(0, 3), random.Next(0, 5));

            PlanRules.Check(run, Plan(run).Steps);
            RunFile twoAreas = Example.RunInTwoAreas(parts, random.Next(1, 3));
            PlanRules.Check(twoAreas, Plan(twoAreas).Steps);
            RunFile withStorage = Example.RunWithStorage(run, 2, parts, "inspection");
            PlanRules.Check(withStorage, Plan(withStorage).Steps);
            RunFile withTwoRacks = Example.RunWithStorage(twoAreas, 1, parts, "machining", "inspection");
            PlanRules.Check(withTwoRacks, Plan(withTwoRacks).Steps);
        }
    }

    [Fact]
    public void A_vehicle_takes_a_part_to_the_area_that_has_the_next_machine()
    {
        Assert.Equal(
            [
                new MoveStep(1, "B1", "arm-1", Seconds(0), Seconds(17), "rack-1", "cnc-1"),
                new ProcessStep(2, "B1", "cnc-1", Seconds(17), Seconds(47), 1),
                // The first vehicle is in the area at the start.
                Transport(3, TransportTask.BringVehicle, 47, 47),
                new MoveStep(4, "B1", "arm-1", Seconds(47), Seconds(64), "cnc-1", null),
                Transport(5, TransportTask.Drive, 64, 84),
                new MoveStep(6, "B1", "arm-2", Seconds(84), Seconds(101), null, "inspection-1"),
                Transport(7, TransportTask.ReleaseVehicle, 101, 101),
                new ProcessStep(8, "B1", "inspection-1", Seconds(101), Seconds(121), 1),
                new MoveStep(
                    9, "B1", "arm-2", Seconds(121), Seconds(138), "inspection-1", "waiting-1"),
            ],
            Plan(Example.RunInTwoAreas()).Steps);

        static TransportStep Transport(int number, TransportTask task, int start, int end) => new(
            number, "B1", "fleet-1", Seconds(start), Seconds(end), task, "machining", "inspection");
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
            Plan(run).Steps);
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

        StorageStep store = Plan(run).Steps.OfType<StorageStep>().Last();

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
            Parts = [run.Parts[0], run.Parts[1] with { Start = "inspection-1-2", EndType = PlaceType.Waiting }],
        };

        // The first part leaves the column 1, which is then as near as the column 3.
        StorageStep store = Plan(run).Steps.OfType<StorageStep>()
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

        StorageStep store = Assert.Single(Plan(run).Steps.OfType<StorageStep>());

        Assert.Equal("robot-machining", store.Device);
        Assert.Equal(2, Plan(run).Steps.Count(step => step is TransportStep { Task: TransportTask.Drive }));
    }

    [Fact]
    public void A_vehicle_takes_a_part_to_the_bay()
    {
        RunFile run = RunWithBay(places: 1);

        PlanningResult.Found plan = Plan(run);

        Assert.Equal("bay-1", plan.Steps.OfType<MoveStep>().Last().To);
        Assert.Equal(2, plan.Steps.Count(step => step is TransportStep { Task: TransportTask.Drive }));
    }

    [Fact]
    public void A_part_can_leave_the_bay_and_come_back()
    {
        RunFile run = RunWithBay(places: 1);
        run = run with { Parts = [run.Parts[0] with { Start = "bay-1" }] };

        MoveStep[] moves = [.. Plan(run).Steps.OfType<MoveStep>()];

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
            plan.Steps.OfType<TransportStep>()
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

        Assert.DoesNotContain(Plan(run).Steps, step => step is TransportStep);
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
        SequencePlanner.MakePlan(run, TimeSpan.Zero));

    private static string ReasonOfNoPlan(RunFile run) => Assert.IsType<PlanningResult.NotPossible>(
        SequencePlanner.MakePlan(run, TimeSpan.Zero)).Reason;
}
