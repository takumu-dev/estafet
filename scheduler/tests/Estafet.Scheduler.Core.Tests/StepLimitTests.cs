using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Plugins.Testing;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

/// <summary>A run always ends, also when a device stays connected and never ends its order. In these
/// tests, a step has a planned time of 20 seconds, and it can take 10 minutes more.</summary>
public sealed class StepLimitTests : IAsyncDisposable
{
    private const string _notEnded =
        "The device machine did not end step 1 of part B1 in its maximum time of 620 seconds.";

    private static readonly TimeSpan _maximum = TimeSpan.FromSeconds(620);

    /// <summary>The timers of the computer count full milliseconds.</summary>
    private static readonly TimeSpan _moment = TimeSpan.FromMilliseconds(1);
    private readonly TestClock _clock = new();
    private readonly FakeTimeProvider _realTime = new();
    private readonly EventRecorder _recorder = new();
    private readonly FakePlanKeeper _keeper = new();
    private readonly FakeDevice _machine;
    private readonly FakeDevice _otherMachine;
    private readonly FakeDevice _fleet;
    private readonly DeviceSet _devices;

    public StepLimitTests()
    {
        JumpingClock workTime = new();
        _machine = new FakeDevice("machine", workTime);
        _otherMachine = new FakeDevice("other", workTime);
        _fleet = new FakeDevice("fleet", workTime);
        _devices = new DeviceSet(
            new Dictionary<string, IArm>(),
            new Dictionary<string, IMachine> { ["machine"] = _machine, ["other"] = _otherMachine },
            new Dictionary<string, IStorageRobot>(),
            new Dictionary<string, IFleetManager> { ["fleet"] = _fleet });
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _devices.DisposeAsync();
        await _machine.DisposeAsync();
        await _otherMachine.DisposeAsync();
        await _fleet.DisposeAsync();
    }

    [Fact]
    public async Task A_step_that_never_ends_ends_the_run_after_its_maximum_time()
    {
        _machine.HoldOrders();
        Task<RunEnded> execution = Execute(_clock, Process(1, "B1"), Process(2, "B1"));
        await WaitForReportsAsync(1);

        _clock.AdvanceTo(_maximum);
        await AssertContinuesAsync(execution);
        _clock.AdvanceTo(_maximum + _moment);

        RunEnded end = await EndOf(execution);
        Assert.Equal(new RunOutcome.Failed("machine", _notEnded), end.Outcome);
        Assert.Equal(_maximum + _moment, end.Time);
        _ = Assert.Single(_machine.Orders);
        StepEnded step = Assert.Single(_recorder.Events.OfType<StepEnded>());
        Assert.Equal((OrderState.Failed, _notEnded), (step.Report.State, step.Report.Failure));
        // The clock can move in larger steps, but the end of the step is always the same.
        Assert.Equal(_maximum, step.Time);
        await WaitForFreeClockAsync();
    }

    [Fact]
    public async Task A_late_step_that_ends_before_its_maximum_time_changes_nothing()
    {
        _machine.HoldOrders();
        Task<RunEnded> execution = Execute(_clock, Process(1, "B1"));
        await WaitForReportsAsync(1);
        _clock.AdvanceTo(_maximum);

        _machine.Permit();

        Assert.IsType<RunOutcome.Done>((await EndOf(execution)).Outcome);
        await WaitForFreeClockAsync();
    }

    /// <summary>A clock that waits for the scheduler stands still until the device has the order, so
    /// it never shows the maximum time.</summary>
    [Fact]
    public async Task An_order_that_no_device_accepts_ends_the_run_also_when_the_clock_stands_still()
    {
        _machine.Accepts = new TaskCompletionSource().Task;
        Task<RunEnded> execution = Execute(_clock, Process(1, "B1"));

        _realTime.Advance(_maximum - _moment);
        await AssertContinuesAsync(execution);
        Assert.NotEqual(0, _clock.Holds);
        _realTime.Advance(_moment);

        RunEnded end = await EndOf(execution);
        Assert.Equal(
            new RunOutcome.Failed(
                "machine", "The device machine did not accept step 1 of part B1 in 620 seconds."),
            end.Outcome);
        Assert.Equal(TimeSpan.Zero, end.Time);
        await WaitForFreeClockAsync();
    }

    /// <summary>The 3D world can be slower than the computer.</summary>
    [Fact]
    public async Task The_time_of_the_computer_does_not_limit_an_accepted_step()
    {
        _machine.HoldOrders();
        Task<RunEnded> execution = Execute(_clock, Process(1, "B1"));
        await WaitForReportsAsync(1);

        _realTime.Advance(10 * _maximum);
        await AssertContinuesAsync(execution);
        _machine.Permit();
        _clock.AdvanceTo(_maximum);

        Assert.IsType<RunOutcome.Done>((await EndOf(execution)).Outcome);
    }

    /// <summary>A lost connection has its own limit of 30 seconds, and a slow computer must not change
    /// the result of a run.</summary>
    [Fact]
    public async Task A_short_maximum_time_does_not_limit_the_time_of_the_computer_to_accept_an_order()
    {
        _machine.Accepts = new TaskCompletionSource().Task;
        Task<RunEnded> execution = Execute(
            _clock, TimeSpan.FromSeconds(1), Process(1, "B1"));

        _realTime.Advance(TimeSpan.FromSeconds(59));
        await AssertContinuesAsync(execution);
        _realTime.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(
            new RunOutcome.Failed(
                "machine", "The device machine did not accept step 1 of part B1 in 60 seconds."),
            (await EndOf(execution)).Outcome);
    }

    [Fact]
    public async Task A_device_that_says_a_later_end_again_and_again_gets_no_more_time()
    {
        _machine.HoldOrders();
        Task<RunEnded> execution = Execute(_clock, Process(1, "B1"));
        await WaitForReportsAsync(1);
        for (int minute = 1; minute <= 10; minute++)
        {
            _clock.AdvanceTo(TimeSpan.FromMinutes(minute));
            _machine.Report(new OrderReport(
                OrderState.Running, ExpectedEnd: TimeSpan.FromMinutes(minute + 2)));
            await WaitForReportsAsync(1 + minute);
        }

        await AssertContinuesAsync(execution);
        _clock.AdvanceTo(_maximum + _moment);

        Assert.Equal(new RunOutcome.Failed("machine", _notEnded), (await EndOf(execution)).Outcome);
    }

    [Fact]
    public async Task The_other_active_orders_end_before_the_run_ends()
    {
        _machine.HoldOrders();
        _otherMachine.HoldOrders();
        Task<RunEnded> execution = Execute(
            _clock,
            Process(1, "B1"),
            Process(2, "B2", "other", plannedSeconds: 60),
            Process(3, "B2", "other"));
        await WaitForReportsAsync(2);

        _clock.AdvanceTo(_maximum + _moment);
        await _recorder.WaitForAsync<StepEnded>();
        await AssertContinuesAsync(execution);
        _otherMachine.Permit();

        Assert.Equal(new RunOutcome.Failed("machine", _notEnded), (await EndOf(execution)).Outcome);
        _ = Assert.Single(_otherMachine.Orders);
        Assert.Equal(
            [OrderState.Failed, OrderState.Done],
            _recorder.Events.OfType<StepEnded>().Select(end => end.Report.State));
    }

    /// <summary>After the first failure, no new step starts, and each active one still has its limit.
    /// </summary>
    [Fact]
    public async Task Two_steps_that_never_end_cannot_keep_the_run_open()
    {
        _machine.HoldOrders();
        _otherMachine.HoldOrders();
        Task<RunEnded> execution = Execute(
            _clock, Process(1, "B1"), Process(2, "B2", "other", plannedSeconds: 60));
        await WaitForReportsAsync(2);

        _clock.AdvanceTo(_maximum + _moment);
        await _recorder.WaitForAsync<StepEnded>();
        await AssertContinuesAsync(execution);
        _clock.AdvanceTo(TimeSpan.FromSeconds(660) + _moment);

        Assert.Equal(new RunOutcome.Failed("machine", _notEnded), (await EndOf(execution)).Outcome);
        Assert.Equal(2, _recorder.Events.OfType<StepEnded>().Count());
    }

    /// <summary>The second order waits until the fleet manager accepts the first one. After the failure,
    /// no vehicle must start to drive.</summary>
    [Theory]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(60)]
    public async Task A_device_that_does_not_accept_an_order_gets_no_more_orders(int secondPlannedSeconds)
    {
        _fleet.Accepts = new TaskCompletionSource().Task;
        Task<RunEnded> execution = Execute(
            _clock, Bring(1, "B1", 20), Bring(2, "B2", secondPlannedSeconds), Bring(3, "B3", 20));

        _realTime.Advance(_maximum);

        Assert.Equal(
            new RunOutcome.Failed(
                "fleet", "The device fleet did not accept step 1 of part B1 in 620 seconds."),
            (await EndOf(execution)).Outcome);
        _ = Assert.Single(_fleet.Orders);
        Assert.Equal(
            [
                "The device fleet did not accept step 1 of part B1 in 620 seconds.",
                "The device fleet did not get step 2 of part B2, because it did not accept an order before.",
                "The device fleet did not get step 3 of part B3, because it did not accept an order before.",
            ],
            _recorder.Events.OfType<StepEnded>().Select(end => end.Report.Failure));
    }

    /// <summary>The two limits come at the same time, and their sequence is random.</summary>
    [Fact]
    public async Task The_run_always_gives_the_same_one_of_two_failures_as_its_reason()
    {
        for (int run = 0; run < 50; run++)
        {
            TestClock clock = new();
            _machine.KnownNumbers.Clear();
            _otherMachine.KnownNumbers.Clear();
            _machine.HoldOrders();
            _otherMachine.HoldOrders();
            int reports = _recorder.Events.OfType<OrderReported>().Count();
            Task<RunEnded> execution = Execute(
                clock, Process(1, "B1"), Process(2, "B2", "other"));
            await WaitForReportsAsync(reports + 2);

            clock.AdvanceTo(_maximum + TimeSpan.FromSeconds(1));

            Assert.Equal(
                new RunOutcome.Failed("machine", _notEnded), (await EndOf(execution)).Outcome);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_limit_also_operates_with_the_clock_of_the_computer(bool accepts)
    {
        _machine.HoldOrders();
        _machine.Accepts = accepts ? Task.CompletedTask : new TaskCompletionSource().Task;
        Task<RunEnded> execution = Execute(new RealClock(_realTime), Process(1, "B1"));
        await WaitForReportsAsync(accepts ? 1 : 0);

        _realTime.Advance(_maximum - TimeSpan.FromMilliseconds(1));
        await AssertContinuesAsync(execution);
        _realTime.Advance(TimeSpan.FromMilliseconds(2));

        Assert.Contains(
            accepts ? "did not end" : "did not accept",
            Assert.IsType<RunOutcome.Failed>((await EndOf(execution)).Outcome).Reason,
            StringComparison.Ordinal);
    }

    /// <summary>A plugin with an error must not stop the end of the run, and its reports come too late.
    /// </summary>
    [Fact]
    public async Task A_plugin_that_continues_to_wait_does_not_keep_the_run_open()
    {
        _machine.HoldOrders();
        _machine.IgnoresTheStop = true;
        Task<RunEnded> execution = Execute(_clock, Process(1, "B1"));
        await WaitForReportsAsync(1);
        _clock.AdvanceTo(_maximum + _moment);
        _ = await EndOf(execution);
        int events = _recorder.Events.Count;

        _machine.Permit();
        await Task.Delay(50, Cancellation);

        Assert.Equal(events, _recorder.Events.Count);
        await WaitForFreeClockAsync();
    }

    /// <summary>The report of the device and the time come through different connections. The result must
    /// not depend on which one is first.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task A_report_that_comes_before_its_time_counts_with_the_time_of_the_end(
        int ticksAfterMaximum, bool isTooLong)
    {
        // The device needs 10 seconds, and its clock is before the clock of the run.
        _machine.ClockStart = _maximum + TimeSpan.FromTicks(ticksAfterMaximum) - TimeSpan.FromSeconds(10);
        Task<RunEnded> execution = Execute(_clock, Process(1, "B1"));
        await WaitForReportsAsync(1);

        _clock.AdvanceTo(_maximum + TimeSpan.FromSeconds(0.5));

        Assert.Equal(
            isTooLong ? new RunOutcome.Failed("machine", _notEnded) : new RunOutcome.Done(),
            (await EndOf(execution)).Outcome);
        Assert.Equal(_maximum, Assert.Single(_recorder.Events.OfType<StepEnded>()).Time);
    }

    private static ProcessStep Process(
        int number, string part, string device = "machine", int plannedSeconds = 20) =>
        new(number, part, device, default, TimeSpan.FromSeconds(plannedSeconds), 1);

    private static TransportStep Bring(int number, string part, int plannedSeconds) => new(
        number, part, "fleet", default, TimeSpan.FromSeconds(plannedSeconds),
        TransportTask.BringVehicle, "west", "east", $"vehicle-{number}");

    private static Task<RunEnded> EndOf(Task<RunEnded> execution) =>
        execution.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);

    /// <summary>A run that ends by mistake needs only some milliseconds for this.</summary>
    private static async Task AssertContinuesAsync(Task execution)
    {
        await Task.Delay(50, Cancellation);
        Assert.False(execution.IsCompleted);
    }

    private Task<RunEnded> Execute(IRunningClock clock, params PlannedStep[] steps) =>
        Execute(clock, TimeSpan.FromMinutes(10), steps);

    private Task<RunEnded> Execute(
        IRunningClock clock, TimeSpan longestDelay, params PlannedStep[] steps) =>
        new Executor(
            _devices,
            clock,
            Example.OrderNumbers(),
            new RunEventPublisher([_recorder]),
            _keeper,
            new SpareParts(Example.Run()),
            new StepLimits(longestDelay, clock, _realTime))
            .ExecuteAsync(new Plan(1, "First plan", default, steps), Cancellation, Cancellation);

    /// <summary>The hold of a limit ends a moment after its step.</summary>
    private async Task WaitForFreeClockAsync()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        while (_clock.Holds != 0)
        {
            await Task.Delay(1, limit.Token);
        }
    }

    private async Task WaitForReportsAsync(int count)
    {
        while (_recorder.Events.OfType<OrderReported>().Count() < count)
        {
            await Task.Delay(1, Cancellation);
        }
    }
}
