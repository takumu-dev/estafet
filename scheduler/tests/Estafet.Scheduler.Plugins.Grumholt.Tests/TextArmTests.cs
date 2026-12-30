using System.Collections.Concurrent;
using Estafet.Scheduler.Plugins.Testing;
using Estafet.Scheduler.TcpConnections;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Plugins.Grumholt.Tests;

/// <summary>The lines are the examples in api/arm-text/examples/.</summary>
public sealed class TextArmTests : IAsyncDisposable
{
    private const string _accepted = "OK\r\n";
    private const string _running = "RUNNING\r\n";
    private const string _done = "DONE\r\n";
    private static readonly string _move = Examples.Read("move");
    private static readonly string _state = Examples.Read("state");
    private static readonly TimeSpan _askInterval = TimeSpan.FromSeconds(3);
    private readonly ConcurrentQueue<string?> _answers = [];
    private readonly JumpingClock _clock = new();
    private readonly FakeTimeProvider _realTime = new();
    private readonly List<OrderReport> _reports = [];
    private readonly LineServer _server;
    private readonly TcpConnection _tcp;
    private readonly LineConnection _lines;
    private readonly TextArm _arm;

    public TextArmTests()
    {
        _server = new LineServer(_ => _answers.TryDequeue(out string? answer) ? answer : null);
        _tcp = new TcpConnection("127.0.0.1", _server.Port, _realTime);
        _lines = new LineConnection(_tcp);
        _arm = new TextArm(
            "arm-3", _lines, new ConnectionKeeper(TimeProvider.System), _clock, _askInterval);
    }

    public async ValueTask DisposeAsync()
    {
        await _arm.DisposeAsync();
        _lines.Dispose();
        _tcp.Dispose();
        await _server.DisposeAsync();
    }

    [Fact]
    public async Task The_plugin_asks_after_each_interval_until_the_order_ends()
    {
        OrderReport last = await MoveAsync(_accepted, _running, _running, _done);

        Assert.Equal([_move, _state, _state, _state], _server.Requests);
        Assert.Equal(
            [
                new OrderReport(OrderState.Accepted),
                new OrderReport(OrderState.Running),
                new OrderReport(OrderState.Done),
            ],
            _reports);
        Assert.Equal(_reports[^1], last);
        Assert.Equal(3 * _askInterval, _clock.Now);
        Assert.Equal(1, _server.Connections);
    }

    [Theory]
    [InlineData("ERROR 1 BUSY\r\n", "The arm refused the order: BUSY.")]
    [InlineData("ERROR 2 UNKNOWN PLACE\r\n", "The arm refused the order: UNKNOWN PLACE.")]
    [InlineData("FAILED 3 NO PART\r\n", "The arm did not complete the order: NO PART.")]
    public async Task An_error_of_the_arm_ends_the_order_with_the_reason(
        string answer, string reason) =>
        Assert.Equal(OrderReport.Failed(reason), await MoveAsync(answer));

    /// <summary>The arm does not do a known number again, so the same command is safe.</summary>
    [Fact]
    public async Task The_plugin_sends_the_order_again_on_a_new_connection()
    {
        OrderReport last = await MoveAsync(_accepted, _running, null, _accepted, _running, _done);

        Assert.Equal(OrderState.Done, last.State);
        Assert.Equal([_move, _state, _state, _move, _state, _state], _server.Requests);
        Assert.Equal(2, _server.Connections);
        // An order that runs does not go back to accepted.
        Assert.Equal(
            [OrderState.Accepted, OrderState.Running, OrderState.Done],
            _reports.Select(report => report.State));
    }

    [Theory]
    [InlineData("ERROR 9 STOPPING\r\n")]
    [InlineData("HTTP/1.1 400 Bad Request\r\n")]
    [InlineData("\r\n")]
    [InlineData("OK\r\nOK\r\n")]
    [InlineData("ERROR 1 büsy\r\n")]
    public async Task An_answer_without_a_state_is_a_connection_problem(string answer)
    {
        OrderReport last = await MoveAsync(answer, _accepted, _done);

        Assert.Equal(OrderState.Done, last.State);
        Assert.Equal([_move, _move, _state], _server.Requests);
        Assert.Equal(2, _server.Connections);
    }

    [Fact]
    public async Task An_answer_without_an_end_is_a_connection_problem()
    {
        OrderReport last = await MoveAsync(new string('A', 300), _accepted, _done);

        Assert.Equal(OrderState.Done, last.State);
        Assert.Equal(2, _server.Connections);
    }

    [Fact]
    public async Task The_plugin_connects_again_when_the_arm_does_not_answer()
    {
        const string silence = "";

        Task<OrderReport> order = MoveAsync(_accepted, silence, _accepted, _done);
        while (_server.Requests.Count < 2)
        {
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }

        _realTime.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(OrderState.Done, (await order).State);
        Assert.Equal([_move, _state, _move, _state], _server.Requests);
        Assert.Equal(2, _server.Connections);
    }

    /// <summary>The clock of a fast run would otherwise go on for minutes before the next question.
    /// </summary>
    [Fact]
    public async Task The_clock_moves_only_between_two_questions_also_after_a_connection_problem()
    {
        _ = await MoveAsync(_accepted, null, _accepted, _done);

        // The two waits, and the end of the order.
        Assert.Equal((0, 3), (_clock.Holds, _clock.TimesFree));
    }

    /// <summary>Does the order of the examples with these answers.</summary>
    private Task<OrderReport> MoveAsync(params string?[] answers)
    {
        foreach (string? answer in answers)
        {
            _answers.Enqueue(answer);
        }

        return _arm.MoveAsync(
            new MoveOrder(7, "B1", "waiting-1", "machine-1"),
            _reports.Add,
            TestContext.Current.CancellationToken);
    }
}
