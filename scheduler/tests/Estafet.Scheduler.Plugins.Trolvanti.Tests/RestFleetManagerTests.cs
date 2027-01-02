using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Estafet.Scheduler.Plugins.Testing;
using Estafet.Scheduler.Plugins.Tests;
using Estafet.Scheduler.RestConnections;

namespace Estafet.Scheduler.Plugins.Trolvanti.Tests;

/// <summary>
/// The messages are the examples in api/fleet/examples/. The tests of the fleet manager compare the
/// same files with api/fleet/openapi.yaml.
/// </summary>
public sealed class RestFleetManagerTests : IAsyncDisposable
{
    private static readonly string _accepted = Read("accepted");
    private static readonly string _toStart = Read("to-start");
    private static readonly string _atStart = Read("at-start");
    private static readonly string _loaded = Read("loaded");
    private static readonly string _toEnd = Read("to-end");
    private static readonly string _atEnd = Read("at-end");
    private static readonly TransportOrder _order = new(7, "B1", "machining", "inspection");
    private static readonly TimeSpan _start = TimeSpan.FromSeconds(5);
    private readonly JumpingClock _clock = new();
    private readonly WatchedTime _realTime = new();
    private readonly ScriptedServer _server = new();
    private readonly HttpClient _http;
    private readonly RestConnection _rest;
    private readonly List<OrderReport> _reports = [];
    private readonly RestFleetManager _fleet;

    public RestFleetManagerTests()
    {
        _http = new HttpClient(_server) { BaseAddress = new Uri("http://fleet-1") };
        _rest = new RestConnection(_http, _realTime);
        _fleet = new RestFleetManager(
            "fleet-1", _rest, new ConnectionKeeper(TimeProvider.System), _clock);
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _fleet.DisposeAsync();
        _rest.Dispose();
        _http.Dispose();
        _server.Dispose();
    }

    [Fact]
    public async Task Each_event_of_a_new_transport_is_one_report()
    {
        _server.AnswerWithEvents(_accepted, _toStart, _atStart);
        _server.Answer(HttpStatusCode.Created, _toStart);

        OrderReport last = await _fleet.BringVehicleAsync(_order, _reports.Add, Cancellation);

        Assert.Equal(
            ["GET /events ", "POST /transports " + Read("new-transport")], _server.Requests);
        Assert.Equal(
            [
                new OrderReport(OrderState.Accepted, _start, Detail: "wait for a vehicle"),
                new OrderReport(
                    OrderState.Running,
                    _start,
                    Detail: "drive to the start",
                    ExpectedEnd: TimeSpan.FromSeconds(25.5),
                    Vehicle: "vehicle-2",
                    Place: "machining-dock-2"),
                new OrderReport(
                    OrderState.Done,
                    _start,
                    TimeSpan.FromSeconds(26),
                    Vehicle: "vehicle-2",
                    Place: "machining-dock-2"),
            ],
            _reports);
        Assert.Equal(_reports[^1], last);
        Assert.Equal(0, _clock.Holds);
    }

    [Fact]
    public async Task The_message_that_the_part_is_loaded_starts_the_drive()
    {
        _server.AnswerWithEvents(_loaded, _toEnd, _atEnd);
        _server.Answer(HttpStatusCode.Accepted, _loaded);

        OrderReport last = await _fleet.DriveAsync(_order, _reports.Add, Cancellation);

        Assert.Equal("POST /transports/7/loaded ", _server.Requests[^1]);
        Assert.Equal(
            [OrderState.Running, OrderState.Running, OrderState.Done],
            _reports.Select(report => report.State));
        Assert.Equal(("vehicle-2", "inspection-dock-1"), (last.Vehicle, last.Place));
    }

    [Fact]
    public async Task The_message_that_the_part_is_unloaded_releases_the_vehicle()
    {
        _server.AnswerWithEvents(Read("completed"));
        _server.Answer(HttpStatusCode.Accepted, _atEnd);

        OrderReport last = await _fleet.ReleaseVehicleAsync(_order, _reports.Add, Cancellation);

        Assert.Equal("POST /transports/7/unloaded ", _server.Requests[^1]);
        Assert.Equal((OrderState.Done, TimeSpan.FromSeconds(80)), (last.State, last.EndedAt));
    }

    [Fact]
    public async Task The_events_of_other_transports_are_not_reports()
    {
        string other = _atStart.Replace("\"order\":7", "\"order\":8", StringComparison.Ordinal);
        _server.AnswerWithEvents(other, _accepted, other, _atStart);
        _server.Answer(HttpStatusCode.Created, _accepted);

        _ = await _fleet.BringVehicleAsync(_order, _reports.Add, Cancellation);

        Assert.Equal(2, _reports.Count);
    }

    /// <summary>The events have no past, so a repeated request must read the state in its answer.
    /// </summary>
    [Fact]
    public async Task After_a_lost_connection_the_answer_to_the_repeated_request_has_the_state()
    {
        _server.AnswerWithEvents(_accepted);
        _server.Answer(HttpStatusCode.Created, _accepted);
        _server.AnswerWithEvents();
        _server.Answer(HttpStatusCode.OK, _atStart);

        OrderReport last = await _fleet.BringVehicleAsync(_order, _reports.Add, Cancellation);

        Assert.Equal(OrderState.Done, last.State);
        Assert.Equal(2, _reports.Count);
        // The order was active, and the clock stands still from the lost connection until the end.
        Assert.Equal((0, 2), (_clock.Holds, _clock.TimesFree));
    }

    /// <summary>A program that does not work any more can still have open connections.</summary>
    [Fact]
    public async Task Events_without_a_sign_of_life_are_a_lost_connection()
    {
        PipeWriter events = _server.AnswerWithOpenEvents();
        _server.Answer(HttpStatusCode.OK, _toStart);
        _server.AnswerWithEvents();
        _server.Answer(HttpStatusCode.OK, _atStart);
        Task<OrderReport> order =
            _fleet.BringVehicleAsync(_order, _reports.Add, Cancellation);

        await WaitUntilWaitStartsAsync(after: 0);
        int waits = _realTime.StartedWaits;
        await WriteAsync(events, "event: alive\ndata: {}\n\n");
        // The sign of life starts the time limit again.
        await WaitUntilWaitStartsAsync(after: waits);
        Assert.Equal(2, _server.Requests.Count);
        _realTime.Advance(TimeSpan.FromSeconds(20));

        OrderReport last = await order.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
        Assert.Equal(OrderState.Done, last.State);
        Assert.Equal(4, _server.Requests.Count);
    }

    [Fact]
    public async Task A_sign_of_life_keeps_the_connection_and_is_not_a_report()
    {
        PipeWriter events = _server.AnswerWithOpenEvents();
        _server.Answer(HttpStatusCode.OK, _toStart);
        Task<OrderReport> order =
            _fleet.BringVehicleAsync(_order, _reports.Add, Cancellation);

        for (int count = 0; count < 5; count++)
        {
            await WriteAsync(events, "event: alive\ndata: {}\n\n");
            _realTime.Advance(TimeSpan.FromSeconds(7));
        }

        await WriteAsync(events, $"event: at_start\ndata: {_atStart}\n\n");
        OrderReport last = await order.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
        Assert.Equal(OrderState.Done, last.State);
        Assert.Equal(2, _server.Requests.Count);
        Assert.Equal(2, _reports.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task A_refused_transport_is_failed_with_the_reason(HttpStatusCode status)
    {
        _server.AnswerWithEvents();
        _server.Answer(status, Read("refusal"));

        Assert.Equal(
            OrderReport.Failed("Not now."),
            await _fleet.BringVehicleAsync(_order, _reports.Add, Cancellation));
    }

    [Fact]
    public async Task A_failed_transport_gives_the_reason_of_the_fleet_manager()
    {
        _server.AnswerWithEvents(_loaded, Read("failed"));
        _server.Answer(HttpStatusCode.Accepted, _loaded);

        OrderReport last = await _fleet.DriveAsync(_order, _reports.Add, Cancellation);

        Assert.Equal(
            (OrderState.Failed, "The vehicle vehicle-2 does not have the part B1."),
            (last.State, last.Failure));
    }

    /// <summary>Writes to the stream, and waits until the plugin read it.</summary>
    private static async Task WriteAsync(PipeWriter events, string text) =>
        _ = await events.WriteAsync(Encoding.UTF8.GetBytes(text), Cancellation)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(10), Cancellation);

    private async Task WaitUntilWaitStartsAsync(int after)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));
        while (_realTime.StartedWaits <= after)
        {
            await Task.Delay(1, limit.Token);
        }
    }

    /// <summary>Returns an example without the spaces.</summary>
    private static string Read(string example) => JsonNode.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "fleet", $"{example}.json")))!.ToJsonString();
}
