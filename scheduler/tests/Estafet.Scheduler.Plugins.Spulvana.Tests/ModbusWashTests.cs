using System.Collections.Concurrent;
using Estafet.Scheduler.Plugins.Testing;
using Estafet.Scheduler.TcpConnections;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Plugins.Spulvana.Tests;

/// <summary>Returns exactly the bytes to send, or null to close the connection.</summary>
/// <param name="message">The number of the request, which is also the number of its answer.</param>
internal delegate string? Answer(int message);

/// <summary>The messages are the examples in api/wash-modbus/examples/.</summary>
public sealed class ModbusWashTests : IAsyncDisposable
{
    private const string _notModbus = "48 54 54 50 2F 31 2E 31 20 34 30 30";
    private static readonly TimeSpan _askInterval = TimeSpan.FromSeconds(1);
    private static readonly Answer _started = Example("started");
    private static readonly Answer _running = Running(180);
    private static readonly Answer _done = Example("done");
    private static readonly Answer _closed = _ => null;
    private readonly ConcurrentQueue<Answer> _answers = [];
    private readonly JumpingClock _clock = new();
    private readonly FakeTimeProvider _realTime = new();
    private readonly List<OrderReport> _reports = [];
    private readonly ModbusServer _server;
    private readonly TcpConnection _tcp;
    private readonly ModbusConnection _modbus;
    private readonly ModbusWash _wash;

    public ModbusWashTests()
    {
        _server = new ModbusServer(_ => _answers.TryDequeue(out Answer? answer)
            ? answer(_server!.Requests.Count)
            : null);
        _tcp = new TcpConnection("127.0.0.1", _server.Port, _realTime);
        _modbus = new ModbusConnection(_tcp);
        _wash = new ModbusWash(
            "wash-1", _modbus, new ConnectionKeeper(TimeProvider.System), _clock, _askInterval);
    }

    public async ValueTask DisposeAsync()
    {
        await _wash.DisposeAsync();
        _modbus.Dispose();
        _tcp.Dispose();
        await _server.DisposeAsync();
    }

    [Fact]
    public async Task The_plugin_reads_the_registers_after_each_interval_until_the_order_ends()
    {
        OrderReport last = await WashAsync(_started, _running, Running(179), Running(178), _done);

        Assert.Equal(
            [
                Examples.Read("start"),
                Examples.Read("read-state"),
                Examples.Read("read-state", 3),
                Examples.Read("read-state", 4),
                Examples.Read("read-state", 5),
            ],
            _server.Requests);
        // The remaining time becomes less with the time of the clock, so the end is always the same.
        Assert.Equal(
            [
                new OrderReport(OrderState.Running, ExpectedEnd: TimeSpan.FromSeconds(180)),
                new OrderReport(OrderState.Done),
            ],
            _reports);
        Assert.Equal(_reports[^1], last);
        Assert.Equal(3 * _askInterval, _clock.Now);
        Assert.Equal(1, _server.Connections);
    }

    /// <summary>The register has full seconds, so a small difference is not a new end.</summary>
    [Fact]
    public async Task A_new_end_is_reported_only_when_it_is_different()
    {
        _ = await WashAsync(_started, _running, _running, Running(200), _done);

        Assert.Equal(
            [TimeSpan.FromSeconds(180), TimeSpan.FromSeconds(202), null],
            _reports.Select(report => report.ExpectedEnd));
    }

    /// <summary>The clocks of the two programs are not equal at each moment, so the difference can be
    /// larger than the rounding.</summary>
    [Fact]
    public void A_difference_of_the_clocks_is_not_a_new_end()
    {
        RemainingTime remaining = new();

        TimeSpan? first = remaining.ExpectedEnd(TimeSpan.FromSeconds(284.734), 20);
        TimeSpan? second = remaining.ExpectedEnd(TimeSpan.FromSeconds(285.774), 20);

        Assert.Equal(TimeSpan.FromSeconds(304.734), first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void A_wash_that_is_late_does_not_move_its_end_with_each_answer()
    {
        RemainingTime remaining = new();

        TimeSpan? planned = remaining.ExpectedEnd(TimeSpan.FromSeconds(100), 20);
        TimeSpan? late = remaining.ExpectedEnd(TimeSpan.FromSeconds(150), 0);

        Assert.Equal(TimeSpan.FromSeconds(120), planned);
        Assert.Equal(planned, late);
    }

    [Fact]
    public async Task A_remaining_time_that_is_too_long_for_the_register_gives_no_end()
    {
        _ = await WashAsync(_started, Running(65535), _done);

        Assert.Null(_reports[0].ExpectedEnd);
    }

    [Theory]
    [InlineData("refused-busy", "The wash refused the order: it does a different order.")]
    [InlineData("refused-no-part", "The wash refused the order: there is no part in it.")]
    [InlineData(
        "refused-unknown-program", "The wash refused the order: it does not have this program.")]
    [InlineData(
        "failed", "The wash did not complete the order. Its log has the reason.")]
    public async Task A_problem_of_the_wash_ends_the_order_with_the_reason(
        string status, string reason)
    {
        Assert.Equal(OrderReport.Failed(reason), await WashAsync(_started, Example(status)));

        Assert.Equal(2, _server.Requests.Count);
    }

    [Fact]
    public async Task An_exception_code_ends_the_order()
    {
        OrderReport last = await WashAsync(_ => "00 01 00 00 00 03 FF 90 03");

        Assert.Equal(
            OrderReport.Failed("The wash refused the request with the Modbus exception code 3."), last);
    }

    [Fact]
    public async Task A_program_number_that_is_too_large_is_not_sent()
    {
        OrderReport last = await _wash.ProcessAsync(
            new ProcessOrder(Examples.Order, "B1", 65536), _reports.Add, Cancellation());

        Assert.Equal(OrderState.Failed, last.State);
        Assert.Empty(_server.Requests);
    }

    /// <summary>The wash does not do a known number again, so the same start is safe.</summary>
    [Fact]
    public async Task The_plugin_sends_the_start_again_on_a_new_connection()
    {
        OrderReport last = await WashAsync(
            _started, _running, _closed, _started, Running(178), _done);

        Assert.Equal(OrderState.Done, last.State);
        Assert.Equal(Examples.Read("start", 4), _server.Requests[3]);
        Assert.Equal(2, _server.Connections);
        Assert.Equal(
            [OrderState.Running, OrderState.Done], _reports.Select(report => report.State));
    }

    [Fact]
    public async Task A_wash_that_cannot_decide_gets_the_same_start_again()
    {
        OrderReport last = await WashAsync(Example("not-now"), _started, _running, _done);

        Assert.Equal(OrderState.Done, last.State);
        Assert.Equal([Examples.Read("start"), Examples.Read("start", 2)], _server.Requests.Take(2));
    }

    /// <summary>The program of the wash started again, and does not know its earlier orders.</summary>
    [Fact]
    public async Task A_wash_that_does_not_know_the_order_gets_it_again()
    {
        OrderReport last = await WashAsync(
            _started, _running, Example("ready"), _started, _running, _done);

        Assert.Equal(OrderState.Done, last.State);
        Assert.Equal(Examples.Read("start", 4), _server.Requests[3]);
        Assert.Equal(2, _server.Connections);
    }

    [Theory]
    [InlineData(_notModbus)]
    [InlineData("00 09 00 00 00 06 FF 10 00 00 00 04")] // The number of a different message.
    [InlineData("00 01 00 07 00 06 FF 10 00 00 00 04")] // A different protocol.
    [InlineData("00 01 00 00 00 06 FF 10 00 00 00 03")] // Fewer registers.
    [InlineData("00 01 00 00 00 06 FF 04 00 00 00 04")] // A different function.
    [InlineData("00 01 00 00 00 02 FF 10")]
    [InlineData("00 01 00 00 00 01 FF")]
    public async Task An_answer_that_is_not_valid_is_a_connection_problem(string answer)
    {
        OrderReport last = await WashAsync(_ => answer, _started, _running, _done);

        Assert.Equal(OrderState.Done, last.State);
        Assert.Equal(2, _server.Connections);
    }

    [Theory]
    [InlineData("00 02 00 00 00 0D FF 04 0A 00 00 00 00 00 01 11 71 00 00")] // Ready with this order.
    [InlineData("00 02 00 00 00 0D FF 04 0A 00 07 00 00 00 01 11 71 00 00")] // An unknown state.
    [InlineData("00 02 00 00 00 0B FF 04 08 00 01 00 B4 00 01 11 71")] // Only four registers.
    [InlineData("00 02 00 00 00 0D FF 04 08 00 01 00 B4 00 01 11 71 00 00")] // An incorrect size.
    public async Task Registers_that_are_not_valid_are_a_connection_problem(string status)
    {
        OrderReport last = await WashAsync(_started, _ => status, _started, _running, _done);

        Assert.Equal(OrderState.Done, last.State);
        Assert.Equal(2, _server.Connections);
    }

    [Fact]
    public async Task The_plugin_connects_again_when_the_wash_does_not_answer()
    {
        Task<OrderReport> order = WashAsync(_started, _ => "", _started, _done);
        while (_server.Requests.Count < 2)
        {
            await Task.Delay(1, Cancellation());
        }

        _realTime.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(OrderState.Done, (await order).State);
        Assert.Equal(2, _server.Connections);
    }

    /// <summary>The clock of a fast run would otherwise go on for minutes before the next question.
    /// </summary>
    [Fact]
    public async Task The_clock_moves_only_between_two_questions_also_after_a_connection_problem()
    {
        _ = await WashAsync(_started, _running, _closed, _started, _running, _done);

        // The two waits, and the end of the order.
        Assert.Equal((0, 3), (_clock.Holds, _clock.TimesFree));
    }

    private static CancellationToken Cancellation() => TestContext.Current.CancellationToken;

    private static Answer Example(string name) => message => Examples.Read(name, message);

    /// <summary>The example with a different remaining time.</summary>
    private static Answer Running(int seconds) => message => Examples.Read("running", message).Replace(
        "00 B4", seconds.ToString("X4", null).Insert(2, " "), StringComparison.Ordinal);

    /// <summary>Does the order of the examples with these answers.</summary>
    private Task<OrderReport> WashAsync(params Answer[] answers)
    {
        foreach (Answer answer in answers)
        {
            _answers.Enqueue(answer);
        }

        return _wash.ProcessAsync(
            new ProcessOrder(Examples.Order, "B1", Examples.Program), _reports.Add, Cancellation());
    }
}
