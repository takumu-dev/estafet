using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Plugins.Testing;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

public sealed class ExecutorTests : IAsyncDisposable
{
    private const int _vehicles = 2;
    private readonly JumpingClock _clock = new();
    private readonly EventRecorder _recorder = new();
    private readonly FakeDevice _arm;
    private readonly FakeDevice _machine;
    private readonly FakeDevice _otherMachine;
    private readonly FakeDevice _robot;
    private readonly FakeDevice _fleet;
    private readonly DeviceSet _devices;
    private readonly Executor _executor;
    private readonly WatchedClock _runningClock;
    private readonly FakePlanKeeper _keeper = new();

    public ExecutorTests()
    {
        _arm = new FakeDevice("arm", _clock);
        _machine = new FakeDevice("machine", _clock);
        _otherMachine = new FakeDevice("other", _clock);
        _robot = new FakeDevice("robot", _clock);
        _fleet = new FakeDevice("fleet", _clock);
        _devices = new DeviceSet(
            new Dictionary<string, IArm> { ["arm"] = _arm },
            new Dictionary<string, IMachine> { ["machine"] = _machine, ["other"] = _otherMachine },
            new Dictionary<string, IStorageRobot> { ["robot"] = _robot },
            new Dictionary<string, IFleetManager> { ["fleet"] = _fleet });
        _runningClock = new WatchedClock(_clock);
        _executor = NewExecutor(_devices, _runningClock);
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _devices.DisposeAsync();
        await _arm.DisposeAsync();
        await _machine.DisposeAsync();
        await _otherMachine.DisposeAsync();
        await _robot.DisposeAsync();
        await _fleet.DisposeAsync();
    }

    [Fact]
    public async Task The_devices_get_the_orders_of_the_plan_with_unique_numbers()
    {
        (_, RunOutcome outcome) = await ExecuteAsync(
            Move(1, "B1", "rack", "machine"), Process(2, "B1"), Move(3, "B1", "machine", "rack"));

        Assert.IsType<RunOutcome.Done>(outcome);
        Assert.Equal(
            [new MoveOrder(1, "B1", "rack", "machine"), new MoveOrder(3, "B1", "machine", "rack")],
            _arm.Orders);
        Assert.Equal([new ProcessOrder(2, "B1", 1)], _machine.Orders);
    }

    [Fact]
    public async Task Each_step_has_events_for_its_start_its_states_and_its_end()
    {
        _ = await ExecuteAsync(Move(1, "B1", "rack", "machine"));

        Assert.Equal(
            ["StepStarted", "OrderReported", "OrderReported", "StepEnded"],
            _recorder.Events.Select(runEvent => runEvent.GetType().Name));
        Assert.Equal(TimeSpan.Zero, _recorder.Events[0].Time);
        Assert.Equal(TimeSpan.FromSeconds(10), _recorder.Events[^1].Time);
    }

    /// <summary>A time of a different clock in the history of a run would be wrong, not only not
    /// exact.</summary>
    [Fact]
    public async Task The_times_of_a_device_with_a_different_clock_do_not_get_into_the_run()
    {
        _arm.ClockStart = TimeSpan.FromHours(1);
        Executor executor = NewExecutor(_devices, new WatchedClock(_clock, devicesUseIt: false));

        _ = await executor.ExecuteAsync(
            PlanOf(Move(1, "B1", "rack", "machine")), Cancellation, Cancellation);

        Assert.All(
            _recorder.Events.OfType<OrderReported>(),
            reported => Assert.Equal(
                (null, null), (reported.Report.AcceptedAt, reported.Report.EndedAt)));
        StepEnded end = Assert.Single(_recorder.Events.OfType<StepEnded>());
        Assert.Equal(TimeSpan.FromSeconds(10), end.Time);
        Assert.Null(end.Report.EndedAt);
    }

    [Fact]
    public async Task Steps_on_different_devices_and_parts_run_at_the_same_time()
    {
        _machine.HoldOrders();
        _otherMachine.HoldOrders();

        Task<RunEnded> execution = ExecuteAsync(
            Process(1, "B1"), new ProcessStep(2, "B2", "other", default, default, 1));
        await WaitForOrdersAsync(_machine, _otherMachine);
        _machine.Permit();
        _otherMachine.Permit();

        Assert.IsType<RunOutcome.Done>((await execution).Outcome);
    }

    [Fact]
    public async Task A_part_goes_into_a_place_only_after_the_other_part_left_it()
    {
        // A second arm brings the next part, so the arms do not wait for each other.
        await using FakeDevice secondArm = new("arm-b", _clock);
        await using DeviceSet devices = new(
            new Dictionary<string, IArm> { ["arm"] = _arm, ["arm-b"] = secondArm },
            new Dictionary<string, IMachine>(),
            new Dictionary<string, IStorageRobot>(),
            new Dictionary<string, IFleetManager>());
        Executor executor = NewExecutor(devices, _runningClock);
        _arm.HoldOrders();

        Task<RunEnded> execution = executor.ExecuteAsync(
            new Plan(
                1,
                "",
                default,
                [
                    Move(1, "B1", "machine", "rack"),
                    Move(2, "B2", "rack-2", "machine") with { Device = "arm-b" },
                ]),
            Cancellation,
            Cancellation);
        await WaitForOrdersAsync(_arm);
        Assert.Empty(secondArm.Orders);
        _arm.Permit();

        Assert.IsType<RunOutcome.Done>((await execution).Outcome);
        _ = Assert.Single(secondArm.Orders);
    }

    [Fact]
    public async Task No_order_starts_after_a_failure_and_the_active_orders_end()
    {
        _otherMachine.HoldOrders();
        _arm.End = OrderReport.Failed("The arm lost the part B1.");

        Task<RunEnded> execution = ExecuteAsync(
            new ProcessStep(1, "B2", "other", default, default, 1),
            Move(2, "B1", "rack", "machine"),
            Process(3, "B1"),
            new ProcessStep(4, "B2", "other", default, default, 2));
        await WaitForOrdersAsync(_otherMachine, _arm);
        Assert.False(execution.IsCompleted);
        _otherMachine.Permit();

        Assert.Equal(
            new RunOutcome.Failed("arm", "The arm lost the part B1."), (await execution).Outcome);
        Assert.Empty(_machine.Orders);
        _ = Assert.Single(_otherMachine.Orders);
        // The order that was active is also complete in the events.
        Assert.Equal(2, _recorder.Events.OfType<StepEnded>().Count());
    }

    /// <summary>A rejected part has steps, but none of them starts before a new plan.</summary>
    [Fact]
    public async Task Steps_that_the_keeper_stops_do_not_start_and_end_the_run_without_a_new_plan()
    {
        _machine.End = new OrderReport(OrderState.Done, Result: PartResult.Rejected);

        (_, RunOutcome outcome) = await ExecuteAsync(
            Process(1, "B1"),
            new ProcessStep(2, "B2", "other", default, default, 1),
            new ProcessStep(3, "B1", "other", default, default, 1));

        Assert.Equal(
            new RunOutcome.Failed(null, "No step can start, but the run is not complete."), outcome);
        Assert.Equal([new ProcessOrder(2, "B2", 1)], _otherMachine.Orders);
    }

    [Fact]
    public async Task A_new_plan_replaces_only_the_steps_that_did_not_start()
    {
        _machine.HoldOrders();
        _arm.HoldOrders();

        Task<RunEnded> execution = ExecuteAsync(
            Process(1, "B1"),
            Move(2, "B2", "rack", "place"),
            Move(3, "B1", "machine", "rack"),
            Move(4, "B3", "rack", "place"));
        await WaitForOrdersAsync(_machine, _arm);
        // The next report changes the plan.
        _keeper.Next = () => new PlanChange.Changed(
            new Plan(2, "", default, [Move(5, "B3", "rack", "other"), Move(6, "B1", "machine", "bay")]),
            _keeper.Active);
        _arm.Permit();
        await WaitForEndsAsync(1);
        _machine.Permit();

        Assert.IsType<RunOutcome.Done>((await execution).Outcome);
        Assert.Equal(["B2", "B3", "B1"], _arm.Orders.Cast<MoveOrder>().Select(order => order.Part));
        Assert.Equal(["place", "other", "bay"], _arm.Orders.Cast<MoveOrder>().Select(order => order.To));
    }

    /// <summary>The arm would take the part out of the machine during the process.</summary>
    [Fact]
    public async Task A_step_of_a_new_plan_waits_for_the_active_steps_of_the_old_plan()
    {
        _machine.HoldOrders();
        _arm.HoldOrders();

        Task<RunEnded> execution = ExecuteAsync(
            Process(1, "B1"), Move(2, "B2", "rack", "place"), Move(3, "B1", "machine", "rack"));
        await WaitForOrdersAsync(_machine, _arm);
        _keeper.Next = () => new PlanChange.Changed(
            new Plan(2, "", default, [Move(4, "B1", "machine", "bay")]), _keeper.Active);
        _arm.Permit();
        await WaitForEndsAsync(1);
        await Task.Delay(50, Cancellation);
        _ = Assert.Single(_arm.Orders);
        _machine.Permit();

        Assert.IsType<RunOutcome.Done>((await execution).Outcome);
        Assert.Equal(new MoveOrder(3, "B1", "machine", "bay"), _arm.Orders[^1]);
    }

    [Fact]
    public async Task A_change_without_a_possible_plan_ends_the_run_after_the_active_orders()
    {
        _machine.HoldOrders();
        _arm.HoldOrders();

        Task<RunEnded> execution = ExecuteAsync(
            Process(1, "B1"), Move(2, "B2", "rack", "place"), Move(3, "B1", "machine", "rack"));
        await WaitForOrdersAsync(_machine, _arm);
        _keeper.Next = () => new PlanChange.NotPossible("There is no free place.");
        _arm.Permit();
        await WaitForEndsAsync(1);
        Assert.False(execution.IsCompleted);
        _machine.Permit();

        Assert.Equal(
            new RunOutcome.Failed(null, "There is no free place."), (await execution).Outcome);
        _ = Assert.Single(_arm.Orders);
        Assert.Equal(2, _recorder.Events.OfType<StepEnded>().Count());
    }

    [Fact]
    public async Task A_stop_before_the_last_part_arrives_does_not_complete_the_run()
    {
        using CancellationTokenSource stop = new();
        _keeper.IsComplete = false;
        _arm.HoldOrders();

        Task<RunEnded> execution = _executor.ExecuteAsync(
            PlanOf(Move(1, "B1", "rack", "machine")), stop.Token, Cancellation);
        await WaitForOrdersAsync(_arm);
        await stop.CancelAsync();
        _arm.Permit();

        Assert.IsType<RunOutcome.Stopped>((await execution).Outcome);
    }

    [Fact]
    public async Task A_stop_lets_the_active_order_end_and_starts_no_other()
    {
        using CancellationTokenSource stop = new();
        _arm.HoldOrders();

        Task<RunEnded> execution = _executor.ExecuteAsync(
            PlanOf(Move(1, "B1", "rack", "machine"), Process(2, "B1")), stop.Token, Cancellation);
        await WaitForOrdersAsync(_arm);
        await stop.CancelAsync();
        Assert.False(execution.IsCompleted);
        _arm.Permit();

        Assert.IsType<RunOutcome.Stopped>((await execution).Outcome);
        Assert.Equal(OrderState.Done, Assert.Single(_recorder.Events.OfType<StepEnded>()).Report.State);
        Assert.Empty(_machine.Orders);
    }

    [Fact]
    public async Task A_stop_refuses_each_release_also_before_the_active_order_ends()
    {
        using CancellationTokenSource stop = new();
        SpareParts spareParts = new(Example.WithSpareParts(Example.Run(parts: 2), "B2"));
        _arm.HoldOrders();

        Task<RunEnded> execution = NewExecutor(_devices, _runningClock, spareParts).ExecuteAsync(
            PlanOf(Move(1, "B1", "rack", "machine"), Process(2, "B1")), stop.Token, Cancellation);
        await WaitForOrdersAsync(_arm);
        await stop.CancelAsync();
        // This type has no spare part, so the reason changes when the executor knows about the stop.
        string beforeStop = "There is no spare part of the type A.";
        while (spareParts.Release("A") == new Checked<string>.NotValid(beforeStop))
        {
            await Task.Delay(1, Cancellation);
        }

        Assert.False(execution.IsCompleted);
        Assert.Equal(
            new Checked<string>.NotValid("A spare part can come into the factory only during a run."),
            spareParts.Release("B"));
        _arm.Permit();
        Assert.IsType<RunOutcome.Stopped>((await execution).Outcome);
    }

    [Fact]
    public async Task An_order_that_does_not_end_is_failed_after_the_abort()
    {
        using CancellationTokenSource abort = new();
        _arm.HoldOrders();

        Task<RunEnded> execution = _executor.ExecuteAsync(
            PlanOf(Move(1, "B1", "rack", "machine")), Cancellation, abort.Token);
        await WaitForOrdersAsync(_arm);
        await abort.CancelAsync();

        Assert.Equal(
            new RunOutcome.Failed("arm", "The scheduler stopped before the order ended."),
            (await execution).Outcome);
        Assert.Equal(
            OrderState.Failed, Assert.Single(_recorder.Events.OfType<StepEnded>()).Report.State);
    }

    /// <summary>A clock that waits for the scheduler must not move between two steps.</summary>
    [Fact]
    public async Task The_clock_stands_still_between_two_steps_and_not_during_a_step()
    {
        _arm.HoldOrders();
        _machine.HoldOrders();

        Task<RunEnded> execution =
            ExecuteAsync(Move(1, "B1", "rack", "machine"), Process(2, "B1"));
        await WaitForOrdersAsync(_arm);
        Assert.Equal((0, 1), (_runningClock.Holds, _runningClock.TimesFree));
        _arm.Permit();
        await WaitForOrdersAsync(_machine);
        Assert.Equal((0, 2), (_runningClock.Holds, _runningClock.TimesFree));
        _machine.Permit();

        Assert.Equal(TimeSpan.FromSeconds(20), (await execution).Time);
        Assert.Equal((0, 3), (_runningClock.Holds, _runningClock.TimesFree));
    }

    /// <summary>A device can get a time before the scheduler gets it. The next step would otherwise
    /// start too early, and only on some computers.</summary>
    [Fact]
    public async Task The_next_step_starts_when_the_clock_shows_the_end_of_the_step_before()
    {
        TestClock clock = new();
        Task<RunEnded> execution = NewExecutor(_devices, clock).ExecuteAsync(
            PlanOf(Move(1, "B1", "rack", "machine"), Process(2, "B1")), Cancellation, Cancellation);
        await WaitForOrdersAsync(_arm);

        // The arm says that it ends at 10 seconds.
        clock.AdvanceTo(TimeSpan.FromSeconds(9.5));
        await Task.Delay(50, Cancellation);
        Assert.Empty(_machine.Orders);
        clock.AdvanceTo(TimeSpan.FromSeconds(10));
        await WaitForOrdersAsync(_machine);
        clock.AdvanceTo(TimeSpan.FromSeconds(20));

        Assert.Equal(TimeSpan.FromSeconds(20), (await execution).Time);
        Assert.Equal(
            [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20)],
            _recorder.Events.OfType<OrderReported>()
                .Where(reported => reported.Report.IsFinal).Select(reported => reported.Time));
    }

    [Fact]
    public async Task The_clock_knows_all_reports_that_arrived()
    {
        _ = await ExecuteAsync(Move(1, "B1", "rack", "machine"), Process(2, "B1"));

        Assert.Equal([1, 1, 2, 2], _runningClock.Reports);
    }

    [Fact]
    public async Task A_step_without_an_order_number_ends_the_run_with_the_reason()
    {
        string folder = Directory.CreateTempSubdirectory("estafet-").FullName;
        OrderNumbers numbers = Assert.IsType<Checked<OrderNumbers>.Valid>(
            OrderNumbers.Open(Path.Combine(folder, "numbers"), new FakeTimeProvider())).Value;
        while (Assert.IsType<Checked<int>.Valid>(numbers.Next()).Value < 99)
        {
            // Only one number is left.
        }

        Directory.Delete(folder, recursive: true);
        Executor executor = new(
            _devices, _runningClock, numbers, new RunEventPublisher([_recorder]), _keeper,
            new SpareParts(Example.Run()), Example.NoStepLimits());

        (_, RunOutcome outcome) = await executor.ExecuteAsync(
            PlanOf(Move(1, "B1", "rack", "machine"), Process(2, "B1")), Cancellation, Cancellation);

        RunOutcome.Failed failure = Assert.IsType<RunOutcome.Failed>(outcome);
        Assert.Null(failure.Device);
        Assert.Contains("order numbers", failure.Reason, StringComparison.Ordinal);
        _ = Assert.Single(_arm.Orders);
        Assert.Empty(_machine.Orders);
    }

    [Fact]
    public async Task All_steps_of_a_transport_have_one_number_and_the_arms_go_to_the_dock()
    {
        (_, RunOutcome outcome) = await ExecuteAsync(
            Process(1, "B1"),
            Transport(2, "B1", TransportTask.BringVehicle),
            Move(3, "B1", "machine", null),
            Transport(4, "B1", TransportTask.Drive),
            Move(5, "B1", null, "rack"),
            Transport(6, "B1", TransportTask.ReleaseVehicle));

        Assert.IsType<RunOutcome.Done>(outcome);
        TransportOrder transport = new(2, "B1", "west", "east");
        Assert.Equal(
            [$"bring {transport}", $"drive {transport}", $"release {transport}"], _fleet.Orders);
        Assert.Equal(
            [
                new MoveOrder(3, "B1", "machine", "west-dock-1"),
                new MoveOrder(4, "B1", "east-dock-1", "rack"),
            ],
            _arm.Orders);
    }

    /// <summary>A later transport could otherwise take the last vehicle before an earlier one.
    /// </summary>
    [Fact]
    public async Task A_transport_starts_only_when_a_vehicle_is_free_for_it()
    {
        _fleet.HoldOrders();
        PlannedStep[] steps =
        [
            .. Enumerable.Range(0, _vehicles + 1).SelectMany(index => new[]
            {
                Transport((3 * index) + 1, $"B{index}", TransportTask.BringVehicle, index % _vehicles),
                Transport((3 * index) + 2, $"B{index}", TransportTask.Drive, index % _vehicles),
                Transport((3 * index) + 3, $"B{index}", TransportTask.ReleaseVehicle, index % _vehicles),
            }),
        ];

        Task<RunEnded> execution = ExecuteAsync(steps);
        await WaitForOrdersAsync(_fleet);
        Assert.Equal(_vehicles, _fleet.Orders.Count);
        _fleet.Permit();

        Assert.IsType<RunOutcome.Done>((await execution).Outcome);
        string[] orders = [.. _fleet.Orders.Select(order => $"{order}")];
        int lastStart = Array.FindIndex(orders, order => order.StartsWith("bring", StringComparison.Ordinal)
            && order.Contains($"B{_vehicles}", StringComparison.Ordinal));
        Assert.Contains(orders[..lastStart], order => order.StartsWith("release", StringComparison.Ordinal));
    }

    /// <summary>The fleet manager selects the vehicles in the sequence of the orders. The network must not
    /// change this sequence, because the same data gives the same run.</summary>
    [Fact]
    public async Task A_device_gets_the_next_order_only_after_it_accepted_the_order_before()
    {
        TaskCompletionSource accepts = new();
        _fleet.Accepts = accepts.Task;

        Task<RunEnded> execution = ExecuteAsync(
            Transport(1, "B1", TransportTask.BringVehicle, vehicle: 0),
            Transport(2, "B2", TransportTask.BringVehicle, vehicle: 1));
        await Task.Delay(50, Cancellation);
        Assert.Equal([$"bring {new TransportOrder(1, "B1", "west", "east")}"], _fleet.Orders);
        accepts.SetResult();

        Assert.IsType<RunOutcome.Done>((await execution).Outcome);
        Assert.Equal(2, _fleet.Orders.Count);
    }

    /// <summary>The web page keeps only the steps that started when a new plan comes.</summary>
    [Fact]
    public async Task A_step_has_its_start_event_before_a_new_plan_can_come()
    {
        TaskCompletionSource accepts = new();
        _fleet.Accepts = accepts.Task;

        Task<RunEnded> execution = ExecuteAsync(
            Transport(1, "B1", TransportTask.BringVehicle, vehicle: 0),
            Transport(2, "B2", TransportTask.BringVehicle, vehicle: 1));

        Assert.Equal(2, _recorder.Events.OfType<StepStarted>().Count());
        accepts.SetResult();
        _ = await execution;
    }

    /// <summary>The trip of an empty vehicle needs much time, so it starts before the part is ready.
    /// </summary>
    [Fact]
    public async Task A_vehicle_comes_during_a_process_and_the_arm_waits_for_both()
    {
        _machine.HoldOrders();

        Task<RunEnded> execution = ExecuteAsync(
            Process(1, "B1"),
            Transport(2, "B1", TransportTask.BringVehicle),
            Move(3, "B1", "machine", null));
        await WaitForOrdersAsync(_machine, _fleet);
        await WaitForEndsAsync(1);
        Assert.Empty(_arm.Orders);
        _machine.Permit();

        Assert.IsType<RunOutcome.Done>((await execution).Outcome);
        _ = Assert.Single(_arm.Orders);
    }

    [Fact]
    public async Task An_arm_does_not_load_a_vehicle_that_is_not_there()
    {
        _fleet.HoldOrders();

        Task<RunEnded> execution = ExecuteAsync(
            Process(1, "B1"),
            Transport(2, "B1", TransportTask.BringVehicle),
            Move(3, "B1", "machine", null));
        await WaitForOrdersAsync(_machine, _fleet);
        await WaitForEndsAsync(1);
        Assert.Empty(_arm.Orders);
        _fleet.Permit();

        Assert.IsType<RunOutcome.Done>((await execution).Outcome);
    }

    [Fact]
    public async Task A_part_does_not_wait_until_its_vehicle_is_free_again()
    {
        _fleet.HoldOrders(after: 2);

        Task<RunEnded> execution = ExecuteAsync(
            Transport(1, "B1", TransportTask.BringVehicle),
            Move(2, "B1", "rack", null),
            Transport(3, "B1", TransportTask.Drive),
            Move(4, "B1", null, "machine"),
            Transport(5, "B1", TransportTask.ReleaseVehicle),
            Process(6, "B1"));
        await WaitForOrdersAsync(_machine);
        Assert.Equal(3, _fleet.Orders.Count);
        _fleet.Permit();

        Assert.IsType<RunOutcome.Done>((await execution).Outcome);
    }

    /// <summary>The part would otherwise wait longer after this step than in the plan.</summary>
    [Fact]
    public async Task Only_a_step_that_starts_a_time_limit_waits_for_its_planned_time()
    {
        TestClock clock = new();
        var planned = TimeSpan.FromSeconds(100);

        Task<RunEnded> execution = NewExecutor(_devices, clock).ExecuteAsync(
            PlanOf(
                Process(1, "B1") with { Start = planned, StartsOnTime = true },
                new ProcessStep(2, "B2", "other", planned, planned, 1)),
            Cancellation,
            Cancellation);
        await WaitForOrdersAsync(_otherMachine);
        clock.AdvanceTo(TimeSpan.FromSeconds(99));
        await Task.Delay(50, Cancellation);
        Assert.Empty(_machine.Orders);
        clock.AdvanceTo(planned);

        Assert.Equal(planned, (await execution).Time);
        _ = Assert.Single(_machine.Orders);
    }

    [Fact]
    public async Task A_stop_ends_the_wait_for_a_planned_time()
    {
        using CancellationTokenSource stop = new();
        TestClock clock = new();

        Task<RunEnded> execution = NewExecutor(_devices, clock).ExecuteAsync(
            PlanOf(Process(1, "B1") with { Start = TimeSpan.FromHours(1), StartsOnTime = true }),
            stop.Token,
            Cancellation);
        Assert.False(execution.IsCompleted);
        await stop.CancelAsync();

        Assert.IsType<RunOutcome.Stopped>((await execution).Outcome);
        Assert.Empty(_machine.Orders);
        Assert.Empty(_recorder.Events);
    }

    [Fact]
    public async Task A_failure_ends_the_wait_for_a_planned_time()
    {
        TestClock clock = new();
        _arm.End = OrderReport.Failed("The arm lost the part B1.");

        Task<RunEnded> execution = NewExecutor(_devices, clock).ExecuteAsync(
            PlanOf(
                Move(1, "B1", "rack", "place"),
                Process(2, "B2") with { Start = TimeSpan.FromHours(1), StartsOnTime = true }),
            Cancellation,
            Cancellation);
        clock.AdvanceTo(TimeSpan.FromSeconds(10));

        Assert.Equal(
            new RunOutcome.Failed("arm", "The arm lost the part B1."), (await execution).Outcome);
        Assert.Empty(_machine.Orders);
    }

    [Fact]
    public async Task A_vehicle_without_a_known_place_ends_the_run_with_the_reason()
    {
        _fleet.DocksAreKnown = false;

        (_, RunOutcome outcome) = await ExecuteAsync(
            Transport(1, "B1", TransportTask.BringVehicle), Move(2, "B1", "machine", null));

        Assert.Equal(
            new RunOutcome.Failed("fleet", "The device did not say where the vehicle is."), outcome);
        Assert.Empty(_arm.Orders);
    }

    [Fact]
    public async Task A_storage_robot_gets_the_row_and_the_column_of_the_cell()
    {
        (_, RunOutcome outcome) = await ExecuteAsync(
            Storage(1, "B1", StorageTask.Retrieve, "cell", "out"),
            Move(2, "B1", "out", "in"),
            Storage(3, "B1", StorageTask.Store, "in", "cell"));

        Assert.IsType<RunOutcome.Done>(outcome);
        Assert.Equal(
            [$"retrieve {new StorageOrder(1, "B1", 2, 5)}", $"store {new StorageOrder(3, "B1", 2, 5)}"],
            _robot.Orders);
    }

    /// <summary>The arm and the robot use the transfer places together.</summary>
    [Fact]
    public async Task A_part_goes_to_a_transfer_place_only_after_the_other_part_left_it()
    {
        _robot.HoldOrders();

        Task<RunEnded> execution = ExecuteAsync(
            Storage(1, "B1", StorageTask.Store, "in", "cell"), Move(2, "B2", "rack", "in"));
        await WaitForOrdersAsync(_robot);
        Assert.Empty(_arm.Orders);
        _robot.Permit();

        Assert.IsType<RunOutcome.Done>((await execution).Outcome);
        _ = Assert.Single(_arm.Orders);
    }

    [Fact]
    public async Task A_part_comes_out_only_after_the_arm_took_the_other_part()
    {
        _arm.HoldOrders();

        Task<RunEnded> execution = ExecuteAsync(
            Move(1, "B1", "out", "rack"), Storage(2, "B2", StorageTask.Retrieve, "cell", "out"));
        await WaitForOrdersAsync(_arm);
        Assert.Empty(_robot.Orders);
        _arm.Permit();

        Assert.IsType<RunOutcome.Done>((await execution).Outcome);
        _ = Assert.Single(_robot.Orders);
    }

    private static StorageStep Storage(
        int number, string part, StorageTask task, string from, string to) =>
        new(number, part, "robot", default, default, from, to, task, Row: 2, Column: 5);

    private static TransportStep Transport(
        int number, string part, TransportTask task, int vehicle = 0) =>
        new(number, part, "fleet", default, default, task, "west", "east", $"vehicle-{vehicle}");

    private static MoveStep Move(int number, string part, string? from, string? to) =>
        new(number, part, "arm", default, default, from, to);

    private static ProcessStep Process(int number, string part) =>
        new(number, part, "machine", default, default, 1);

    private Executor NewExecutor(
        DeviceSet devices, IRunningClock clock, SpareParts? spareParts = null) => new(
        devices,
        clock,
        Example.OrderNumbers(),
        new RunEventPublisher([_recorder]),
        _keeper,
        spareParts ?? new SpareParts(Example.Run()),
        Example.NoStepLimits());

    private static Plan PlanOf(params PlannedStep[] steps) => new(1, "First plan", default, steps);

    private static async Task WaitForOrdersAsync(params FakeDevice[] devices)
    {
        while (devices.Any(device => device.Orders.Count == 0))
        {
            await Task.Delay(1, Cancellation);
        }
    }

    private async Task WaitForEndsAsync(int count)
    {
        while (_recorder.Events.OfType<StepEnded>().Count() < count)
        {
            await Task.Delay(1, Cancellation);
        }
    }

    private Task<RunEnded> ExecuteAsync(params PlannedStep[] steps) =>
        _executor.ExecuteAsync(PlanOf(steps), Cancellation, Cancellation);
}
