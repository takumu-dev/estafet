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
        }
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
