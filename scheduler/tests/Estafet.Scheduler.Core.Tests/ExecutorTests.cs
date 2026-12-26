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
    private readonly JumpingClock _clock = new();
    private readonly EventRecorder _recorder = new();
    private readonly FakeDevice _arm;
    private readonly FakeDevice _machine;
    private readonly FakeDevice _otherMachine;
    private readonly DeviceSet _devices;
    private readonly Executor _executor;
    private readonly WatchedClock _runningClock;

    public ExecutorTests()
    {
        _arm = new FakeDevice("arm", _clock);
        _machine = new FakeDevice("machine", _clock);
        _otherMachine = new FakeDevice("other", _clock);
        _devices = new DeviceSet(
            new Dictionary<string, IArm> { ["arm"] = _arm },
            new Dictionary<string, IMachine> { ["machine"] = _machine, ["other"] = _otherMachine });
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
            new Dictionary<string, IMachine>());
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

    [Fact]
    public async Task A_rejected_part_ends_the_run_with_the_reason()
    {
        _machine.End = new OrderReport(OrderState.Done, Result: PartResult.Rejected);

        (_, RunOutcome outcome) = await ExecuteAsync(Process(1, "B1"), Process(2, "B1"));

        Assert.Equal(
            new RunOutcome.Failed(
                "machine", "The part B1 is rejected, and this factory has no place for it."),
            outcome);
        _ = Assert.Single(_machine.Orders);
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
            _devices, _runningClock, numbers, new RunEventPublisher([_recorder]));

        (_, RunOutcome outcome) = await executor.ExecuteAsync(
            PlanOf(Move(1, "B1", "rack", "machine"), Process(2, "B1")), Cancellation, Cancellation);

        RunOutcome.Failed failure = Assert.IsType<RunOutcome.Failed>(outcome);
        Assert.Null(failure.Device);
        Assert.Contains("order numbers", failure.Reason, StringComparison.Ordinal);
        _ = Assert.Single(_arm.Orders);
        Assert.Empty(_machine.Orders);
    }

    private static MoveStep Move(int number, string part, string from, string to) =>
        new(number, part, "arm", default, default, from, to);

    private static ProcessStep Process(int number, string part) =>
        new(number, part, "machine", default, default, 1);

    private Executor NewExecutor(DeviceSet devices, IRunningClock clock) => new(
        devices,
        clock,
        Example.OrderNumbers(),
        new RunEventPublisher([_recorder]));

    private static Plan PlanOf(params PlannedStep[] steps) => new(1, "First plan", default, steps);

    private static async Task WaitForOrdersAsync(params FakeDevice[] devices)
    {
        while (devices.Any(device => device.Orders.Count == 0))
        {
            await Task.Delay(1, Cancellation);
        }
    }

    private Task<RunEnded> ExecuteAsync(params PlannedStep[] steps) =>
        _executor.ExecuteAsync(PlanOf(steps), Cancellation, Cancellation);
}
