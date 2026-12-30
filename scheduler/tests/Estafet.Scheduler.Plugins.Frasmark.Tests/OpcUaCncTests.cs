using Estafet.Scheduler.Plugins.Testing;
using Opc.Ua.ISA95.JobControl.V2;

namespace Estafet.Scheduler.Plugins.Frasmark.Tests;

/// <summary>
/// The messages are the examples in api/cnc-opcua/examples/. The tests of the CNC use the same files.
/// </summary>
public sealed class OpcUaCncTests : IAsyncLifetime
{
    private static readonly TimeSpan _start = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);
    private readonly JumpingClock _clock = new();
    private readonly List<OrderReport> _reports = [];
    private TestCnc? _program;
    private OpcUaCnc? _cnc;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private TestCnc Program => _program ?? throw new InvalidOperationException("Not started.");

    private OpcUaCnc Tested => _cnc ?? throw new InvalidOperationException("Not started.");

    public async ValueTask InitializeAsync()
    {
        _program = await TestCnc.StartAsync();
        _cnc = new OpcUaCnc(
            "cnc-1",
            new Uri(_program.Address),
            new ConnectionKeeper(TimeProvider.System),
            _clock);
    }

    public async ValueTask DisposeAsync()
    {
        if (_program is not null)
        {
            await _program.DisposeAsync();
        }

        if (_cnc is not null)
        {
            await _cnc.DisposeAsync();
        }
    }

    [Fact]
    public async Task The_messages_are_those_of_the_examples()
    {
        Task<OrderReport> order = StartAsync();
        await WaitForReportsAsync(1);
        Program.Show(OrderState.Running);
        await WaitForReportsAsync(2);
        Program.Show(OrderState.Done);

        OrderReport last = await order.WaitAsync(_patience, Cancellation);

        Assert.Equal(
            [
                new OrderReport(OrderState.Accepted, _start),
                new OrderReport(OrderState.Running, _start),
                new OrderReport(OrderState.Done, _start, TimeSpan.FromSeconds(25)),
            ],
            _reports);
        Assert.Equal(_reports[^1], last);
        Assert.True(
            TestCnc.Example<ISA95JobOrderDataType>("job-order").IsEqual(
                Assert.Single(Program.Orders)),
            "The job order is different from the example.");
    }

    [Fact]
    public async Task Two_states_that_come_together_are_two_reports()
    {
        Task<OrderReport> order = StartAsync();
        await WaitForReportsAsync(1);

        Program.Show(OrderState.Running);
        Program.Show(OrderState.Done);

        _ = await order.WaitAsync(_patience, Cancellation);
        Assert.Equal(
            [OrderState.Accepted, OrderState.Running, OrderState.Done],
            _reports.Select(report => report.State));
    }

    [Fact]
    public async Task A_failed_job_gives_the_reason_of_the_machine()
    {
        Program.Show(OrderState.Failed);

        Assert.Equal(
            new OrderReport(
                OrderState.Failed,
                _start,
                TimeSpan.FromSeconds(9),
                Failure: "The CNC program stopped."),
            await StartAsync().WaitAsync(_patience, Cancellation));
    }

    [Theory]
    [InlineData(1UL << 32, "The machine says that the job order is not valid.")]
    [InlineData((1UL << 4) | (1UL << 33), "The machine is busy with a different job.")]
    [InlineData((1UL << 4) | (1UL << 34), "The part B1 is not in the machine.")]
    [InlineData((1UL << 4) | (1UL << 35), "The machine does not know the program 1.")]
    [InlineData(1UL << 3, "The machine refused the job with the status 8.")]
    public async Task A_refused_job_is_failed_with_a_reason(ulong status, string reason)
    {
        Program.Status = status;

        Assert.Equal(
            OrderReport.Failed(reason), await StartAsync().WaitAsync(_patience, Cancellation));
    }

    [Fact]
    public async Task The_plugin_calls_again_when_the_machine_cannot_start_now()
    {
        Program.Status = TestCnc.NotNow;
        Task<OrderReport> order = StartAsync();
        while (Program.Orders.Count == 0)
        {
            await Task.Delay(1, Cancellation);
        }

        Program.Status = TestCnc.NoError;
        Program.Show(OrderState.Done);

        Assert.Equal(OrderState.Done, (await order.WaitAsync(_patience, Cancellation)).State);
        Assert.True(Program.Orders.Count > 1, "The plugin called only one time.");
    }

    /// <summary>The clock of a fast run would otherwise go on for minutes before the next question.
    /// </summary>
    [Fact]
    public async Task The_clock_stands_still_only_while_there_is_no_answer()
    {
        Task<OrderReport> order = StartAsync();
        Assert.Equal(1, _clock.Holds);
        await WaitForReportsAsync(1);
        Assert.Equal(0, _clock.Holds);

        Program.Disconnect();
        await WaitForHoldsAsync(1);
        Program.Reconnect();
        await WaitForHoldsAsync(0);

        Program.Show(OrderState.Done);
        _ = await order.WaitAsync(_patience, Cancellation);
        Assert.Equal((0, 2), (_clock.Holds, _clock.TimesFree));
    }

    /// <summary>With an interval of 0, some servers send nothing while no value changes. The end of a
    /// job of 30 seconds was then 1 second late.</summary>
    [Fact]
    public async Task The_machine_shows_often_that_the_connection_is_good()
    {
        Task<OrderReport> order = StartAsync();
        await WaitForReportsAsync(1);

        (double interval, uint count) = Assert.Single(Program.Subscriptions);

        Assert.True(interval > TestCnc.ShortestInterval, "The plugin asks for no interval.");
        Assert.InRange(interval * count, 1, 5000);
        Program.Show(OrderState.Done);
        _ = await order.WaitAsync(_patience, Cancellation);
    }

    private Task<OrderReport> StartAsync() => Tested.ProcessAsync(
        new ProcessOrder(7, "B1", 1),
        report =>
        {
            lock (_reports)
            {
                _reports.Add(report);
            }
        },
        Cancellation);

    private Task WaitForHoldsAsync(int holds) => WaitUntilAsync(() => _clock.Holds == holds);

    private Task WaitForReportsAsync(int count) => WaitUntilAsync(() =>
    {
        lock (_reports)
        {
            return _reports.Count == count;
        }
    });

    private static async Task WaitUntilAsync(Func<bool> isTrue)
    {
        using CancellationTokenSource limit = new(_patience);
        while (!isTrue())
        {
            await Task.Delay(1, limit.Token);
        }
    }
}
