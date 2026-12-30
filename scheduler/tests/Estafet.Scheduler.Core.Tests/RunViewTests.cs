using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Plugins.Testing;
using Estafet.Scheduler.Runs;
using Estafet.Scheduler.WebApi;

namespace Estafet.Scheduler.Tests;

/// <summary>The tests of the web API show the correct changes. These are the wrong ones.</summary>
public sealed class RunViewTests
{
    private readonly RunView _view = new(Example.Run(), new JumpingClock());

    [Fact]
    public void A_run_that_ended_does_not_start_again()
    {
        _view.Observe(new RunStarted(TimeSpan.FromSeconds(1)));
        _view.Observe(new RunEnded(TimeSpan.FromSeconds(2), new RunOutcome.Done()));

        _ = Assert.Throws<InvalidOperationException>(
            () => _view.Observe(new RunStarted(TimeSpan.FromSeconds(3))));
        Assert.Equal(RunState.Done, _view.Read().State);
    }

    [Fact]
    public void The_page_shows_which_vehicle_has_the_part_and_when_it_arrives()
    {
        RunView view = new(Example.RunInTwoAreas(), new JumpingClock());
        TransportStep bring = Transport(1, TransportTask.BringVehicle);
        MoveStep load = new(2, "B1", "arm-1", default, default, "rack-1", null);
        TransportStep drive = Transport(3, TransportTask.Drive);
        TransportStep release = Transport(4, TransportTask.ReleaseVehicle);
        Assert.Equal(DeviceState.Connecting, view.Read().Vehicles[0].State);
        view.Observe(new DeviceReady(default, "fleet-1"));
        view.Observe(PlanWith(bring, load, drive, release));
        view.Observe(new RunStarted(default));
        Assert.Equal(
            new VehicleMessage(
                "vehicle-1", "Acme", "Car 1", DeviceState.Ready, "machining-dock-1", null, null),
            view.Read().Vehicles[0]);

        Do(view, bring, _atStart);
        Do(view, load, new OrderReport(OrderState.Done));
        Assert.Equal("vehicle-1", view.Read().Parts[0].Place);
        view.Observe(new StepStarted(default, 1, drive));
        view.Observe(new OrderReported(default, 1, drive, new OrderReport(
            OrderState.Running,
            ExpectedEnd: TimeSpan.FromSeconds(30),
            Vehicle: "vehicle-1",
            Place: "inspection-dock-1")));

        RunMessage run = view.Read();
        Assert.Equal(
            ("inspection-dock-1", "B1", 30.0, DeviceState.Busy),
            (run.Vehicles[0].Place, run.Vehicles[0].Part, run.Vehicles[0].ExpectedArrival,
                run.Vehicles[0].State));
        Assert.Equal(("vehicle-1", 30.0), (run.Steps[2].Vehicle, run.Steps[2].ExpectedEnd));
        Assert.Equal(
            DeviceState.Busy, run.Devices.Single(device => device.Name == "fleet-1").State);
        Assert.Equal(DeviceState.Ready, run.Vehicles[1].State);

        view.Observe(new StepEnded(default, 1, drive, _atEnd));
        Do(view, release, _atEnd);
        Assert.Equal(
            ((string?)null, (double?)null, DeviceState.Ready),
            (view.Read().Vehicles[0].Part, view.Read().Vehicles[0].ExpectedArrival,
                view.Read().Vehicles[0].State));
    }

    [Fact]
    public void A_new_plan_replaces_only_the_steps_that_did_not_start()
    {
        MoveStep Move(int number, string to) =>
            new(number, "B1", "arm-2", default, default, "waiting-1", to);
        MoveStep started = Move(1, "waiting-2");
        _view.Observe(PlanWith(started, Move(2, "waiting-3")));
        _view.Observe(new RunStarted(default));
        _view.Observe(new StepStarted(default, 1, started));

        _view.Observe(PlanWith(Move(3, "waiting-1")));
        _view.Observe(new StepEnded(default, 1, started, new OrderReport(OrderState.Done)));

        Assert.Equal(
            [(1, StepState.Done), (3, StepState.Planned)],
            _view.Read().Steps.Select(step => (step.Planned.Number, step.State)));
        Assert.Equal(2, _view.Read().Plans.Count);
    }

    [Fact]
    public void The_page_shows_that_the_storage_robot_moves_the_part_into_the_cell()
    {
        RunView view = new(
            Example.RunWithStorage(Example.Run(), 1, 2, "inspection"), new JumpingClock());
        StorageStep store = new(
            1, "B1", "robot-inspection", default, default, "inspection-in", "inspection-1-2",
            StorageTask.Store, Row: 1, Column: 2);
        view.Observe(PlanWith(store));
        view.Observe(new RunStarted(default));

        view.Observe(new StepStarted(default, 1, store));
        Assert.Equal("robot-inspection", view.Read().Parts[0].Place);
        view.Observe(new StepEnded(default, 1, store, new OrderReport(OrderState.Done)));

        RunMessage run = view.Read();
        Assert.Equal("inspection-1-2", run.Parts[0].Place);
        Assert.Equal(
            (StepTask.Store, "inspection-in", "inspection-1-2"),
            (run.Steps[0].Planned.Task, run.Steps[0].Planned.From, run.Steps[0].Planned.To));
        Assert.Contains(run.Devices, device => device is { Name: "robot-inspection", Vendor: "Acme" });
    }

    [Fact]
    public void The_page_shows_the_state_of_each_part()
    {
        RunFile run = Example.WithSpareParts(Example.Run(parts: 4), "B2", "B3");
        RunView view = new(
            run with
            {
                Parts = [.. run.Parts.Select(part =>
                    part.Name == "B4" ? part with { Arrival = TimeSpan.FromSeconds(60) } : part)],
            },
            new JumpingClock());
        MoveStep move = new(1, "B1", "arm-2", default, default, "waiting-1", "inspection-1");
        MoveStep last = move with { Number = 2, From = "inspection-1", To = "waiting-1" };
        view.Observe(PlanWith(move, last));
        Assert.Equal(
            [PartProgress.InProcess, PartProgress.Spare, PartProgress.Spare, PartProgress.Expected],
            StatesIn(view));

        view.Observe(new RunStarted(default));
        view.Observe(new PartArrived(default, "B2"));
        Do(view, move, new OrderReport(OrderState.Done));
        Assert.Equal([PartProgress.InProcess, PartProgress.InProcess], StatesIn(view).Take(2));
        Do(view, last, new OrderReport(OrderState.Done));
        view.Observe(new PartRejected(TimeSpan.FromSeconds(70), "B2", "It is not good."));

        Assert.Equal(
            [PartProgress.Complete, PartProgress.Rejected, PartProgress.Spare, PartProgress.Expected],
            StatesIn(view));
        Assert.Equal(
            [null, new RejectionMessage(70, "It is not good."), null, null],
            view.Read().Parts.Select(part => part.Rejection));
    }

    [Fact]
    public void The_page_shows_when_the_old_plan_continued_and_why()
    {
        _view.Observe(new PlanMissed(TimeSpan.FromSeconds(30), "The search needed too much time."));

        Assert.Equal(
            [new MissedPlanMessage(30, "The search needed too much time.")],
            _view.Read().MissedPlans);
    }

    /// <summary>The page gets the limits of the scenario, so it has no times of its own.</summary>
    [Fact]
    public void The_page_shows_the_time_limits_between_the_types_of_machines()
    {
        RunView view = new(
            Example.Run() with
            {
                TimeLimits =
                [
                    new TimeLimit(
                        "heat", "inspection", TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(60)),
                ],
            },
            new JumpingClock());

        RunMessage run = view.Read();

        Assert.Equal([new TimeLimitMessage("heat", "inspection", 40, 60)], run.TimeLimits);
        Assert.Equal(
            [("arm-2", null), ("inspection-1", "inspection")],
            run.Devices.Select(device => (device.Name, device.MachineType)));
    }

    private static IEnumerable<PartProgress> StatesIn(RunView view) =>
        view.Read().Parts.Select(part => part.State);

    private static readonly OrderReport _atStart =
        new(OrderState.Done, Vehicle: "vehicle-1", Place: "machining-dock-1");

    private static readonly OrderReport _atEnd =
        new(OrderState.Done, Vehicle: "vehicle-1", Place: "inspection-dock-1");

    private static void Do(RunView view, PlannedStep step, OrderReport end)
    {
        view.Observe(new StepStarted(default, step.Number, step));
        view.Observe(new StepEnded(default, step.Number, step, end));
    }

    private static TransportStep Transport(int number, TransportTask task) => new(
        number, "B1", "fleet-1", default, default, task, "machining", "inspection",
        "vehicle-1");

    [Fact]
    public void A_run_cannot_be_done_before_it_starts() =>
        Assert.Throws<InvalidOperationException>(
            () => _view.Observe(new RunEnded(TimeSpan.FromSeconds(1), new RunOutcome.Done())));

    /// <summary>The page does not use how good the plan is.</summary>
    private static PlanMade PlanWith(params PlannedStep[] steps)
    {
        PlanQuality quality = new(0, 0, default);
        return new PlanMade(default, new Plan(1, "Test", default, steps), quality, quality);
    }
}
