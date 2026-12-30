using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

/// <summary>Each test breaks one rule of a correct plan.</summary>
public sealed class PlanCheckTests
{
    /// <summary>Bring, load, process and so on. The numbers in the tests are these.</summary>
    private static readonly RunFile _twoAreas = Example.RunInTwoAreas() with
    {
        TimeLimits = [new TimeLimit("cnc", "inspection", Seconds(60), Seconds(90))],
    };

    [Fact]
    public void A_correct_plan_has_its_quality() =>
        Assert.Equal(new PlanQuality(0, 0, Seconds(138)), QualityOf(_twoAreas, PlanFor(_twoAreas)));

    [Theory]
    [InlineData(60, 90, 0, 0)]
    [InlineData(53, 90, 1, 0)]
    [InlineData(40, 53, 1, 1)]
    public void A_wait_can_be_late_or_too_long(int planned, int maximum, int late, int rejected)
    {
        RunFile run = _twoAreas with
        {
            TimeLimits = [new TimeLimit("cnc", "inspection", Seconds(planned), Seconds(maximum))],
        };

        // The wait is 54 s: load, drive and unload.
        Assert.Equal(new PlanQuality(rejected, late, Seconds(138)), QualityOf(run, PlanFor(_twoAreas)));
    }

    [Fact]
    public void A_step_with_a_wrong_number_is_not_correct() => AssertProblem(
        "The step 7 has a wrong number.", 2, step => step with { Number = 7 });

    [Fact]
    public void Steps_in_a_wrong_sequence_are_not_correct() => AssertProblem(
        "The step 4 starts before the step 3.", 3, step => step.Later(Seconds(60)));

    [Fact]
    public void A_step_for_an_unknown_part_is_not_correct() => AssertProblem(
        "The step 3 is for the unknown part B9.", 3, step => step with { Part = "B9" });

    [Fact]
    public void A_step_for_an_unknown_device_is_not_correct() => AssertProblem(
        "The step 3 is for the unknown device cnc-9.", 3, step => step with { Device = "cnc-9" });

    [Fact]
    public void A_process_that_is_too_short_is_not_correct() => AssertProblem(
        "The step 3 has a wrong duration.", 3, step => step with { End = step.End - Seconds(1) });

    [Fact]
    public void A_drive_that_is_too_short_is_not_correct() => AssertProblem(
        "The step 5 has a wrong duration.", 5, step => step with { End = step.End - Seconds(1) });

    [Fact]
    public void An_arm_movement_that_is_too_short_is_not_correct() => AssertProblem(
        "The step 9 has a wrong duration.", 9, step => step with { End = step.End - Seconds(1) });

    [Fact]
    public void The_release_of_a_vehicle_needs_no_time() => AssertProblem(
        "The step 7 has a wrong duration.",
        step => step is TransportStep { Task: TransportTask.ReleaseVehicle },
        step => step with { End = step.End + Seconds(1) });

    [Fact]
    public void The_part_must_be_on_the_vehicle() => AssertProblem(
        "The part B1 is not on the vehicle of the step 5.",
        step => step is TransportStep,
        step => ((TransportStep)step) with { StartArea = "inspection" });

    [Fact]
    public void The_part_must_be_in_the_machine() => AssertProblem(
        "The part B1 is not in the machine of the step 3.", 3, step => step with
        {
            Device = "inspection-1",
        });

    /// <summary>The second transport of the part starts with a different vehicle before the first one
    /// ends.</summary>
    [Fact]
    public void A_part_has_one_transport_at_a_time()
    {
        Part part = _twoAreas.Parts[0];
        RunFile run = _twoAreas with
        {
            Parts = [part with { Steps = [.. part.Steps, part.Steps[0]] }],
        };
        PlannedStep[] steps = [.. PlanFor(run)];
        // The other vehicle is in the area in which the second transport starts.
        TransportStep[] second = [.. steps.OfType<TransportStep>().TakeLast(3)];
        foreach (TransportStep step in second)
        {
            steps[step.Number - 1] = step with { Vehicle = "vehicle-2" };
        }

        steps[second[0].Number - 1] = steps[second[0].Number - 1].Later(-Seconds(1));

        Assert.Equal(
            "The part B1 has two transports at the same time.", ProblemOf(run, InSequence(steps)));
    }

    [Fact]
    public void A_part_does_one_step_at_a_time() => AssertProblem(
        "The part B1 does two steps at the same time.",
        9,
        step => step with { Start = step.Start - Seconds(1), End = step.End - Seconds(1) });

    [Fact]
    public void A_part_must_be_where_the_arm_takes_it() => AssertProblem(
        "The part B1 is not where the step 9 takes it.",
        9,
        step => ((MoveStep)step) with { From = "waiting-1" });

    [Fact]
    public void An_arm_does_not_reach_a_different_area() => AssertProblem(
        "The device arm-1 cannot reach the places of the step 9.",
        9,
        step => step with { Device = "arm-1" });

    [Fact]
    public void A_place_must_be_in_the_area_of_the_part() => AssertProblem(
        "The place rack-1 of the step 9 is not in the area inspection.",
        9,
        step => ((MoveStep)step) with { To = "rack-1" });

    [Fact]
    public void The_programs_must_be_those_of_the_route()
    {
        RunFile run = _twoAreas;
        run = run with { Parts = [run.Parts[0] with { Steps = [new RouteStep("cnc", 1)] }] };

        Assert.Equal(
            "The part B1 does not have the processes of its route.",
            ProblemOf(run, PlanFor(_twoAreas)));
    }

    [Fact]
    public void A_part_must_come_to_its_end()
    {
        Assert.Equal(
            "The part B1 is not at its end.", ProblemOf(_twoAreas, [.. PlanFor(_twoAreas).SkipLast(1)]));
        Assert.Equal("The part B1 is not at its end.", ProblemOf(
            _twoAreas with { Parts = [_twoAreas.Parts[0] with { EndType = PlaceType.Bay }] }, []));
    }

    [Fact]
    public void A_step_before_a_time_limit_must_start_on_time() => AssertProblem(
        "The step 3 starts a time limit, but it can start too early.",
        3,
        step => ((ProcessStep)step) with { StartsOnTime = false });

    [Fact]
    public void A_device_must_accept_the_part()
    {
        IReadOnlyList<PlannedStep> steps = PlanFor(_twoAreas);

        Assert.Equal(
            "The device arm-1 does not accept the part B1.",
            ProblemOf(
                _twoAreas with
                {
                    Arms = [.. _twoAreas.Arms.Select(arm => arm with { AcceptedTypes = ["A"] })],
                },
                steps));
        Assert.Equal(
            "The device cnc-1 does not accept the part B1.",
            ProblemOf(
                _twoAreas with
                {
                    Machines =
                    [
                        .. _twoAreas.Machines.Select(machine => machine with { AcceptedTypes = ["A"] }),
                    ],
                },
                steps));
    }

    [Fact]
    public void The_empty_trip_of_a_vehicle_needs_its_time() => AssertProblem(
        "The step 1 has a wrong duration.",
        1,
        // This vehicle is in the other area.
        step => ((TransportStep)step) with { Vehicle = "vehicle-2" },
        step => step is TransportStep transport ? transport with { Vehicle = "vehicle-2" } : step);

    [Fact]
    public void A_vehicle_must_be_known() => AssertProblem(
        "The vehicle vehicle-9 is unknown.",
        1,
        step => ((TransportStep)step) with { Vehicle = "vehicle-9" });

    [Fact]
    public void A_vehicle_does_one_transport_at_a_time() => AssertProblem(
        "The vehicle vehicle-1 does two transports at the same time.",
        7,
        step => ((TransportStep)step) with { Task = TransportTask.BringVehicle });

    [Fact]
    public void An_arm_loads_the_vehicle_after_it_came() => AssertProblem(
        "The arms do not load and unload the vehicle vehicle-1 for the step 5.",
        1,
        // The vehicle is there only when the arm is ready.
        step => step with { Start = Seconds(50), End = Seconds(50) },
        sortAgain: true);

    /// <summary>The two steps start together, and the executor starts them in the sequence of the plan.
    /// </summary>
    [Fact]
    public void An_arm_loads_the_vehicle_only_after_its_call()
    {
        PlannedStep[] steps = [.. PlanFor(_twoAreas)];
        int call = Array.FindIndex(
            steps, step => step is TransportStep { Task: TransportTask.BringVehicle });
        int load = Array.FindIndex(steps, step => step is MoveStep { To: null });
        steps[call] = steps[call] with { Start = steps[load].Start, End = steps[load].Start };
        (steps[call], steps[load]) = (steps[load], steps[call]);
        steps = InSequence(steps);

        Assert.Equal(
            "The arms do not load and unload the vehicle vehicle-1 for the step 5.",
            ProblemOf(_twoAreas, steps));
    }

    [Fact]
    public void A_device_has_one_part_at_a_time()
    {
        // The parts end in different places, so only the devices can have two parts.
        RunFile run = Example.RunWithStorage(Example.Run(parts: 2), 1, 4, "inspection");
        PlannedStep[] first = [.. PlanFor(run with { Parts = [run.Parts[0]] })];
        PlannedStep[] second =
            [.. PlanFor(run with { Parts = [run.Parts[1]] }).Select(step => step.Later(Seconds(5)))];

        Assert.Equal(
            "robot-inspection has the parts B1 and B2 at the same time.",
            ProblemOf(run, InSequence([.. first, .. second])));
    }

    [Fact]
    public void An_area_does_not_have_more_parts_than_waiting_places()
    {
        RunFile run = Example.RunWithStorage(Example.Run(parts: 2, places: 1), 1, 4, "inspection");
        PlannedStep[] steps =
        [
            Retrieve("B1", 0, 1),
            Move("B1", 12, "inspection-out", "inspection-1"),
            new ProcessStep(0, "B1", "inspection-1", Seconds(29), Seconds(49), 1),
            // The first part is in the machine, and the only waiting place must stay free for it.
            Retrieve("B2", 29, 2),
            Move("B2", 41, "inspection-out", "waiting-1"),
            Move("B1", 58, "inspection-1", "inspection-in"),
            Store("B1", 75, 3),
            Move("B2", 75, "waiting-1", "inspection-1"),
            new ProcessStep(0, "B2", "inspection-1", Seconds(92), Seconds(112), 1),
            Move("B2", 112, "inspection-1", "inspection-in"),
            Store("B2", 129, 4),
        ];

        Assert.Equal(
            "The area inspection has 2 parts, but only 1 waiting places.",
            ProblemOf(run, InSequence(steps)));

        static MoveStep Move(string part, int start, string from, string to) =>
            new(0, part, "arm-2", Seconds(start), Seconds(start + 17), from, to);

        static StorageStep Retrieve(string part, int start, int column) => new(
            0, part, "robot-inspection", Seconds(start), Seconds(start + 12), $"inspection-1-{column}",
            "inspection-out", StorageTask.Retrieve, 1, column);

        static StorageStep Store(string part, int start, int column) => new(
            0, part, "robot-inspection", Seconds(start), Seconds(start + 12), "inspection-in",
            $"inspection-1-{column}", StorageTask.Store, 1, column);
    }

    [Fact]
    public void A_storage_robot_must_reach_the_cell()
    {
        RunFile run = Example.RunWithStorage(Example.Run(), 1, 3, "inspection");
        IReadOnlyList<PlannedStep> steps = PlanFor(run);

        Assert.Equal(
            "The device robot-inspection cannot reach the places of the step 1.",
            ProblemOf(run, [((StorageStep)steps[0]) with { Column = 2 }, .. steps.Skip(1)]));
    }

    private static TimeSpan Seconds(int seconds) => TimeSpan.FromSeconds(seconds);

    private static IReadOnlyList<PlannedStep> PlanFor(RunFile run) =>
        Assert.IsType<PlanningResult.Found>(new Planner(new NoOptimizer()).MakePlan(run)).Best.Steps;

    private static PlanQuality QualityOf(RunFile run, IReadOnlyList<PlannedStep> steps) =>
        Assert.IsType<Checked<PlanQuality>.Valid>(PlanCheck.Check(run, FactoryState.AtStart(run), steps)).Value;

    private static string ProblemOf(RunFile run, IReadOnlyList<PlannedStep> steps) =>
        Assert.IsType<Checked<PlanQuality>.NotValid>(PlanCheck.Check(run, FactoryState.AtStart(run), steps)).Reason;

    /// <summary>Changes some steps in the plan for two areas.</summary>
    private static void AssertProblem(
        string problem, Func<PlannedStep, bool> select, Func<PlannedStep, PlannedStep> change) =>
        Assert.Equal(problem, ProblemOf(
            _twoAreas, [.. PlanFor(_twoAreas).Select(step => select(step) ? change(step) : step)]));

    /// <summary>Changes the step with this number in the plan for two areas, and then all steps.
    /// </summary>
    private static void AssertProblem(
        string problem,
        int number,
        Func<PlannedStep, PlannedStep> change,
        Func<PlannedStep, PlannedStep>? changeAll = null,
        bool sortAgain = false)
    {
        PlannedStep[] steps =
        [
            .. PlanFor(_twoAreas)
                .Select(step => step.Number == number ? change(step) : step)
                .Select(changeAll ?? (step => step)),
        ];

        Assert.Equal(problem, ProblemOf(_twoAreas, sortAgain ? InSequence(steps) : steps));
    }

    private static PlannedStep[] InSequence(PlannedStep[] steps) =>
    [
        .. steps.OrderBy(step => step.Start).Select((step, index) => step with { Number = index + 1 }),
    ];
}
