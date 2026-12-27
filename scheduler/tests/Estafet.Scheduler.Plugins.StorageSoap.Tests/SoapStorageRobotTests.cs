using System.Net;
using Estafet.Scheduler.Plugins.Testing;
using Estafet.Scheduler.Plugins.Tests;

namespace Estafet.Scheduler.Plugins.StorageSoap.Tests;

/// <summary>
/// The messages are the examples in api/storage-soap/examples/. The tests of the robot program use the
/// same files.
/// </summary>
public sealed class SoapStorageRobotTests : IAsyncDisposable
{
    private static readonly string _accepted = Examples.Read("store-accepted");
    private static readonly string _running = Examples.Read("running");
    private static readonly string _done = Examples.Read("done");
    private static readonly string _refusal = Examples.Read("refusal");
    private static readonly TimeSpan _start = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _askInterval = TimeSpan.FromSeconds(3);
    private static readonly StorageOrder _order = new(7, "B1", Row: 2, Column: 3);
    private readonly JumpingClock _clock = new();
    private readonly ScriptedServer _server = new();
    private readonly HttpClient _http;
    private readonly SoapConnection _soap;
    private readonly List<OrderReport> _reports = [];
    private readonly SoapStorageRobot _robot;

    public SoapStorageRobotTests()
    {
        _http = new HttpClient(_server) { BaseAddress = new Uri("http://storage-robot-1/storage") };
        _soap = new SoapConnection(_http);
        _robot = new SoapStorageRobot(
            "storage-robot-1",
            _soap,
            new ConnectionKeeper(TimeProvider.System),
            _clock,
            _askInterval);
    }

    public static TheoryData<string> AllExamples => [.. Examples.All()];

    public async ValueTask DisposeAsync()
    {
        await _robot.DisposeAsync();
        _soap.Dispose();
        _http.Dispose();
        _server.Dispose();
    }

    [Theory]
    [MemberData(nameof(AllExamples))]
    public void Each_example_has_the_form_in_the_description_of_the_service(string example) =>
        Examples.Validate(Examples.Read(example));

    [Fact]
    public async Task The_plugin_asks_after_each_interval_until_the_order_ends()
    {
        _server.Answer(HttpStatusCode.OK, _accepted);
        _server.Answer(HttpStatusCode.OK, _running);
        _server.Answer(HttpStatusCode.OK, _running);
        _server.Answer(HttpStatusCode.OK, _done);

        OrderReport last = await StoreAsync();

        string question = "POST /storage " + Examples.Read("get-order");
        Assert.Equal(
            ["POST /storage " + Examples.Read("store"), question, question, question],
            _server.Requests);
        Assert.Equal(
            [
                new OrderReport(OrderState.Accepted, _start),
                new OrderReport(OrderState.Running, _start),
                new OrderReport(OrderState.Done, _start, TimeSpan.FromSeconds(25)),
            ],
            _reports);
        Assert.Equal(_reports[^1], last);
        Assert.Equal(3 * _askInterval, _clock.Now);
    }

    [Fact]
    public async Task A_part_comes_out_of_its_cell_with_the_same_steps()
    {
        _server.Answer(HttpStatusCode.OK, Examples.Read("retrieve-accepted"));
        _server.Answer(HttpStatusCode.OK, _done);

        OrderReport last = await _robot.RetrieveAsync(
            _order, _reports.Add, TestContext.Current.CancellationToken);

        Assert.Equal(OrderState.Done, last.State);
        Assert.Equal("POST /storage " + Examples.Read("retrieve"), _server.Requests[0]);
    }

    [Fact]
    public async Task A_refused_order_is_failed_with_the_reason()
    {
        _server.Answer(HttpStatusCode.InternalServerError, _refusal);

        Assert.Equal(
            OrderReport.Failed("The cell in row 2 and column 3 has the part A1."),
            await StoreAsync());
    }

    [Fact]
    public async Task A_failed_move_gives_the_reason_of_the_robot()
    {
        _server.Answer(HttpStatusCode.OK, _accepted);
        _server.Answer(HttpStatusCode.OK, Examples.Read("failed"));

        OrderReport last = await StoreAsync();

        Assert.Equal(OrderState.Failed, last.State);
        Assert.Equal("The part B1 is not on the fork.", last.Failure);
    }

    [Fact]
    public async Task The_plugin_sends_the_order_again_after_a_connection_problem()
    {
        _server.Answer(HttpStatusCode.OK, _accepted);
        _server.Fail();
        _server.Answer(
            HttpStatusCode.InternalServerError,
            _refusal.Replace("cell_full", "unavailable", StringComparison.Ordinal));
        _server.Answer(HttpStatusCode.OK, _done);

        Assert.Equal(OrderState.Done, (await StoreAsync()).State);
        string store = "POST /storage " + Examples.Read("store");
        Assert.Equal(
            [store, "POST /storage " + Examples.Read("get-order"), store, store], _server.Requests);
    }

    /// <summary>A different program at the address must not end the order as done or failed.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("<html>Not found</html>")]
    [InlineData("""<Envelope xmlns="http://schemas.xmlsoap.org/soap/envelope/"><Body/></Envelope>""")]
    public async Task An_answer_that_is_not_a_soap_message_is_a_connection_problem(string answer)
    {
        _server.Answer(HttpStatusCode.NotFound, answer);
        _server.Answer(HttpStatusCode.OK, _done);

        Assert.Equal(OrderState.Done, (await StoreAsync()).State);
        Assert.Equal(2, _server.Requests.Count);
    }

    /// <summary>A document type can define entities that need much memory. SOAP does not permit one.
    /// </summary>
    [Fact]
    public async Task An_answer_with_a_document_type_is_a_connection_problem()
    {
        _server.Answer(HttpStatusCode.OK, "<!DOCTYPE a>" + _done);
        _server.Answer(HttpStatusCode.OK, _done);

        Assert.Equal(OrderState.Done, (await StoreAsync()).State);
        Assert.Equal(2, _server.Requests.Count);
    }

    [Theory]
    [InlineData("<state>done</state>", "<state>finished</state>")]
    [InlineData("<acceptedAt>5</acceptedAt>", "")]
    [InlineData("<acceptedAt>5</acceptedAt>", "<acceptedAt>soon</acceptedAt>")]
    [InlineData("<endedAt>25</endedAt>", "<endedAt>INF</endedAt>")]
    [InlineData("<endedAt>25</endedAt>", "<endedAt>1e200</endedAt>")]
    public async Task An_order_with_an_incorrect_field_is_a_connection_problem(
        string field, string incorrect)
    {
        _server.Answer(
            HttpStatusCode.OK, _done.Replace(field, incorrect, StringComparison.Ordinal));
        _server.Answer(HttpStatusCode.OK, _done);

        Assert.Equal(TimeSpan.FromSeconds(25), (await StoreAsync()).EndedAt);
        Assert.Equal(2, _server.Requests.Count);
    }

    /// <summary>The clock of a fast run would otherwise go on for minutes before the next question.
    /// </summary>
    [Fact]
    public async Task The_clock_moves_only_between_two_questions_also_after_a_connection_problem()
    {
        _server.Answer(HttpStatusCode.OK, _accepted);
        _server.Fail();
        _server.Answer(HttpStatusCode.OK, _running);
        _server.Answer(HttpStatusCode.OK, _done);

        _ = await StoreAsync();

        // The two waits, and the end of the order.
        Assert.Equal((0, 3), (_clock.Holds, _clock.TimesFree));
    }

    [Fact]
    public async Task The_robot_is_ready_when_it_answers()
    {
        _server.Fail();
        _server.Answer(HttpStatusCode.InternalServerError, _refusal);

        await _robot.WaitUntilReadyAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, _server.Requests.Count);
    }

    private Task<OrderReport> StoreAsync() =>
        _robot.StoreAsync(_order, _reports.Add, TestContext.Current.CancellationToken);
}
