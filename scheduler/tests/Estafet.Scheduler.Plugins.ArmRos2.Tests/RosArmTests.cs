using Estafet.Scheduler.Plugins.Testing;
using Rosidl.Messages.EstafetArm;

namespace Estafet.Scheduler.Plugins.ArmRos2.Tests;

/// <summary>The plugin uses the action in api/arm-ros2 correctly.</summary>
public sealed class RosArmTests : IAsyncLifetime
{
    private static readonly TimeSpan _start = TimeSpan.FromSeconds(TestArm.AcceptedAt);
    private static readonly TimeSpan _end = TimeSpan.FromSeconds(TestArm.EndedAt);
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);
    private readonly JumpingClock _clock = new();
    private readonly List<OrderReport> _reports = [];
    private TestArm? _program;
    private RosArm? _arm;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private TestArm Program => _program ?? throw new InvalidOperationException("Not started.");

    private RosArm Tested => _arm ?? throw new InvalidOperationException("Not started.");

    public async ValueTask InitializeAsync()
    {
        Ros.SkipTestWithoutRos();
        _program = new TestArm();
        _arm = new RosArm(
            "arm-1", _program.Address, TimeProvider.System, _clock);
        await _arm.WaitUntilReadyAsync(Cancellation).WaitAsync(_patience, Cancellation);
    }

    public async ValueTask DisposeAsync()
    {
        if (_arm is not null)
        {
            await _arm.DisposeAsync();
        }

        if (_program is not null)
        {
            await _program.DisposeAsync();
        }
    }

    /// <summary>The clock of a fast run waits for exactly these two reports.</summary>
    [Fact]
    public async Task An_order_has_one_report_when_it_runs_and_one_when_it_ended()
    {
        Task<OrderReport> order = StartAsync();
        await WaitUntilAsync(() => Reports().Count == 1);

        Program.Show(OrderState.Done);

        OrderReport last = await order.WaitAsync(_patience, Cancellation);
        Assert.Equal(
            [
                new OrderReport(OrderState.Running),
                new OrderReport(OrderState.Done, _start, _end),
            ],
            Reports());
        Assert.Equal(Reports()[^1], last);
        MovePartActionGoal goal = Assert.Single(Program.Goals);
        Assert.Equal(
            (7, "B1", "waiting-1", "cnc-1"),
            (goal.Order, goal.Part, goal.FromPlace, goal.ToPlace));
    }

    [Fact]
    public async Task A_failed_order_has_the_reason_of_the_arm()
    {
        Program.Show(OrderState.Failed);

        Assert.Equal(
            new OrderReport(OrderState.Failed, _start, _end, Failure: "The arm lost the part B1."),
            await StartAsync().WaitAsync(_patience, Cancellation));
    }

    [Fact]
    public async Task An_aborted_goal_is_a_failed_order()
    {
        Program.Aborts = true;

        Assert.Equal(
            OrderReport.Failed("The arm ended the order without a result."),
            await StartAsync().WaitAsync(_patience, Cancellation));
    }

    /// <summary>The clock of a fast run would otherwise go on for minutes before the next question.
    /// </summary>
    [Fact]
    public async Task The_clock_stands_still_only_while_there_is_no_answer()
    {
        Task<OrderReport> order = StartAsync();
        Assert.Equal(1, _clock.Holds);
        await WaitUntilAsync(() => _clock.Holds == 0);

        Program.Disconnect();
        await WaitUntilAsync(() => _clock.Holds == 1);
        Program.Reconnect();
        await WaitUntilAsync(() => _clock.Holds == 0);

        Program.Show(OrderState.Done);
        _ = await order.WaitAsync(_patience, Cancellation);
        Assert.Equal((0, 2), (_clock.Holds, _clock.TimesFree));
    }

    private static async Task WaitUntilAsync(Func<bool> isTrue)
    {
        using CancellationTokenSource limit = new(_patience);
        while (!isTrue())
        {
            await Task.Delay(1, limit.Token);
        }
    }

    private Task<OrderReport> StartAsync() => Tested.MoveAsync(
        new MoveOrder(7, "B1", "waiting-1", "cnc-1"),
        report =>
        {
            lock (_reports)
            {
                _reports.Add(report);
            }
        },
        Cancellation);

    private List<OrderReport> Reports()
    {
        lock (_reports)
        {
            return [.. _reports];
        }
    }
}
