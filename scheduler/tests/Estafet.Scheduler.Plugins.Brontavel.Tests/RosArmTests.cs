using Estafet.Scheduler.Plugins.Testing;
using Rosidl.Messages.EstafetArm;

namespace Estafet.Scheduler.Plugins.Brontavel.Tests;

/// <summary>The plugin uses the action in api/arm-ros2 correctly.</summary>
public sealed class RosArmTests : IAsyncLifetime
{
    private static readonly TimeSpan _start = TimeSpan.FromSeconds(TestArm.AcceptedAt);
    private static readonly TimeSpan _end = TimeSpan.FromSeconds(TestArm.EndedAt);
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);
    // The plugin makes this pause before it tries again.
    private static readonly TimeSpan _pause = TimeSpan.FromSeconds(1);
    private static readonly MoveOrder _order = new(7, "B1", "waiting-1", "cnc-1");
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

    /// <summary>The web page would otherwise show that the order ended at the start of the run.
    /// </summary>
    [Fact]
    public async Task A_refused_order_has_no_times()
    {
        Program.RefuseOrders();

        Assert.Equal(
            OrderReport.Failed("The arm is busy with the order 3."),
            await StartAsync().WaitAsync(_patience, Cancellation));
    }

    /// <summary>The order would otherwise wait without an end, and hold the clock.</summary>
    [Fact]
    public async Task An_arm_that_does_not_answer_is_asked_again()
    {
        WatchedTime realTime = new();
        await using RosArm arm = new("arm-1", Program.Address, realTime, _clock);
        Task ready = arm.WaitUntilReadyAsync(Cancellation);
        await LetTimePassUntilAsync(() => ready.IsCompleted, realTime);
        Program.Answers.Reset();
        Program.Show(OrderState.Done);
        Task<OrderReport> order = arm.MoveAsync(_order, _ => { }, Cancellation);
        await LetTimePassUntilAsync(() => Program.WasAsked, realTime);
        realTime.Advance(TimeSpan.FromSeconds(6));
        Program.Answers.Set();

        await LetTimePassUntilAsync(() => order.IsCompleted, realTime);

        Assert.Equal(OrderState.Done, (await order).State);
        Assert.Equal([7, 7], Program.OrderNumbers);
    }

    /// <summary>The new program does not know the goal that the old one accepted, so it cannot say how
    /// the goal ended.</summary>
    [Fact]
    public async Task An_arm_that_starts_again_after_it_accepted_an_order_gets_the_order_again()
    {
        bool isNew = false;

        OrderReport last = await Tested.MoveAsync(_order, StartArmAgain, Cancellation)
            .WaitAsync(_patience, Cancellation);

        Assert.Equal(new OrderReport(OrderState.Done, _start, _end), last);
        Assert.Equal([7, 7], Program.OrderNumbers);

        void StartArmAgain(OrderReport report)
        {
            if (!isNew)
            {
                isNew = true;
                Program.StartAgain();
                Program.Show(OrderState.Done);
            }
        }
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

    /// <summary>Moves the time only in the pauses of the plugin, so that a slow computer does not come
    /// to a time limit.</summary>
    private static Task LetTimePassUntilAsync(Func<bool> isTrue, WatchedTime realTime) =>
        WaitUntilAsync(() =>
        {
            if (realTime.ShortestWait <= _pause)
            {
                realTime.Advance(_pause);
            }

            return isTrue();
        });

    private static async Task WaitUntilAsync(Func<bool> isTrue)
    {
        using CancellationTokenSource limit = new(_patience);
        while (!isTrue())
        {
            await Task.Delay(1, limit.Token);
        }
    }

    private Task<OrderReport> StartAsync() => Tested.MoveAsync(
        _order,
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
