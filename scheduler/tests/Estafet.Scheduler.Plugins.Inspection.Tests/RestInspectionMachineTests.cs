using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Estafet.Scheduler.Plugins.Testing;

namespace Estafet.Scheduler.Plugins.Inspection.Tests;

/// <summary>
/// The messages are the examples in api/inspection/examples/. The tests of the inspection machine
/// compare the same files with api/inspection/openapi.yaml.
/// </summary>
public sealed class RestInspectionMachineTests : IAsyncDisposable
{
    private static readonly string _accepted = Read("accepted");
    private static readonly string _running = Read("running");
    private static readonly string _done = Read("done");
    private static readonly TimeSpan _start = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _askInterval = TimeSpan.FromSeconds(3);
    private readonly CountingClock _clock = new();
    private readonly ScriptedServer _server = new();
    private readonly HttpClient _http;
    private readonly List<OrderReport> _reports = [];
    private readonly RestInspectionMachine _machine;

    public RestInspectionMachineTests()
    {
        _http = new HttpClient(_server) { BaseAddress = new Uri("http://inspection-1") };
        _machine = new RestInspectionMachine(
            "inspection-1",
            _http,
            new ConnectionKeeper(TimeProvider.System),
            _clock,
            _askInterval);
    }

    public async ValueTask DisposeAsync()
    {
        await _machine.DisposeAsync();
        _http.Dispose();
        _server.Dispose();
    }

    [Fact]
    public async Task The_plugin_asks_after_each_interval_until_the_order_ends()
    {
        _server.Answer(HttpStatusCode.Created, _accepted);
        _server.Answer(HttpStatusCode.OK, _running);
        _server.Answer(HttpStatusCode.OK, _running);
        _server.Answer(HttpStatusCode.OK, _done);

        OrderReport last = await ProcessAsync();

        Assert.Equal(
            [
                "POST /inspections " + Read("new-inspection"),
                "GET /inspections/7 ",
                "GET /inspections/7 ",
                "GET /inspections/7 ",
            ],
            _server.Requests);
        Assert.Equal(
            [
                new OrderReport(OrderState.Accepted, _start),
                new OrderReport(OrderState.Running, _start),
                new OrderReport(
                    OrderState.Done,
                    _start,
                    TimeSpan.FromSeconds(25),
                    Result: PartResult.Accepted),
            ],
            _reports);
        Assert.Equal(_reports[^1], last);
        Assert.Equal(3 * _askInterval, _clock.Now);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task A_refused_order_is_failed_with_the_reason(HttpStatusCode status)
    {
        _server.Answer(status, Read("refusal"));

        Assert.Equal(OrderReport.Failed("Not now."), await ProcessAsync());
    }

    [Fact]
    public async Task A_failed_inspection_gives_the_reason_of_the_machine()
    {
        _server.Answer(HttpStatusCode.Created, Read("failed"));

        OrderReport last = await ProcessAsync();

        Assert.Equal(OrderState.Failed, last.State);
        Assert.Equal("The inspection program stopped.", last.Failure);
    }

    [Fact]
    public async Task The_plugin_sends_the_order_again_after_a_connection_problem()
    {
        _server.Answer(HttpStatusCode.Created, _accepted);
        _server.Fail();
        _server.Answer(HttpStatusCode.ServiceUnavailable, Read("refusal"));
        _server.Answer(HttpStatusCode.OK, _done);

        Assert.Equal(OrderState.Done, (await ProcessAsync()).State);
        Assert.Equal(
            ["POST", "GET", "POST", "POST"],
            _server.Requests.Select(request => request.Split(' ')[0]));
    }

    /// <summary>The clock of a fast run would otherwise go on for minutes before the next question.
    /// </summary>
    [Fact]
    public async Task The_clock_moves_only_between_two_questions_also_after_a_connection_problem()
    {
        _server.Answer(HttpStatusCode.Created, _accepted);
        _server.Fail();
        _server.Answer(HttpStatusCode.OK, _running);
        _server.Answer(HttpStatusCode.OK, _done);

        _ = await ProcessAsync();

        // The two waits, and the end of the order.
        Assert.Equal((0, 3), (_clock.Holds, _clock.TimesFree));
    }

    [Fact]
    public async Task The_machine_is_ready_when_it_answers()
    {
        _server.Fail();
        _server.Answer(HttpStatusCode.NotFound, Read("refusal"));

        await _machine.WaitUntilReadyAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, _server.Requests.Count);
    }

    /// <summary>Returns an example without the spaces.</summary>
    private static string Read(string example) => JsonNode.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "inspection", $"{example}.json")))!.ToJsonString();

    private Task<OrderReport> ProcessAsync() => _machine.ProcessAsync(
        new ProcessOrder(7, "B1", 1), _reports.Add, TestContext.Current.CancellationToken);

    /// <summary>Counts how many times the clock can move.</summary>
    private sealed class CountingClock : IRunClock
    {
        private readonly JumpingClock _clock = new();

        public TimeSpan Now => _clock.Now;

        public int Holds { get; private set; }

        public int TimesFree { get; private set; }

        public IClockHold Hold()
        {
            Holds++;
            return new CountedHold(this, _clock.Hold());
        }

        private sealed class CountedHold(CountingClock clock, IClockHold hold) : IClockHold
        {
            public Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken)
            {
                clock.TimesFree++;
                return hold.WaitUntilAsync(time, cancellationToken);
            }

            public void Dispose()
            {
                clock.Holds--;
                clock.TimesFree++;
            }
        }
    }

    /// <summary>Gives one prepared answer for each request.</summary>
    private sealed class ScriptedServer : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body)?> _answers = [];

        public List<string> Requests { get; } = [];

        public void Answer(HttpStatusCode status, string body) => _answers.Enqueue((status, body));

        public void Fail() => _answers.Enqueue(null);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add($"{request.Method} {request.RequestUri?.AbsolutePath} {body}");
            return _answers.Dequeue() is (HttpStatusCode status, string answer)
                ? new HttpResponseMessage(status)
                {
                    Content = new StringContent(answer, Encoding.UTF8, "application/json"),
                }
                : throw new HttpRequestException("The connection stopped.");
        }
    }
}
