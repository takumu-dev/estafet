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
            Places = [.. run.Places, new Place("inspection-2", "inspection", PlaceType.Machine)],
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
            Places = [.. run.Places, new Place("eye-2", "machining", PlaceType.Machine)],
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

    private static TimeSpan Seconds(int seconds) => TimeSpan.FromSeconds(seconds);

    private static PlanningResult.Found Plan(RunFile run) => Assert.IsType<PlanningResult.Found>(
        SequencePlanner.MakePlan(run, TimeSpan.Zero));

    private static string ReasonOfNoPlan(RunFile run) => Assert.IsType<PlanningResult.NotPossible>(
        SequencePlanner.MakePlan(run, TimeSpan.Zero)).Reason;
}
