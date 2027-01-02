using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Plugins.Testing;
using Estafet.Scheduler.Runs;
using HotChocolate.Execution;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

/// <summary>The full scheduler with devices of the test, and no other program.</summary>
public sealed class SchedulerAppTests : IAsyncDisposable
{
    /// <summary>All orders of the run end before this time.</summary>
    private static readonly TimeSpan _end = TimeSpan.FromSeconds(60);
    private readonly string _folder = Directory.CreateTempSubdirectory("estafet-").FullName;
    private readonly TestClock _clock = new();
    private readonly EventRecorder _recorder = new();
    private readonly FakeTimeProvider _realTime = new();
    private readonly FakeDevice _arm;
    private readonly FakeDevice _machine;
    private readonly List<FakeDevice> _moreDevices = [];
    private RunFile _run = Example.Run();
    private DeviceSet _devices;
    private IScheduleOptimizer? _optimizer;
    private WebApplication? _app;
    private bool _stopsAtEnd;

    public SchedulerAppTests()
    {
        JumpingClock workTime = new();
        _arm = new FakeDevice("arm-2", workTime) { RunClock = _clock };
        _machine = new FakeDevice("inspection-1", workTime) { RunClock = _clock };
        _devices = new DeviceSet(
            new Dictionary<string, IArm> { [_arm.Name] = _arm },
            new Dictionary<string, IMachine> { [_machine.Name] = _machine },
            new Dictionary<string, IStorageRobot>(),
            new Dictionary<string, IFleetManager>());
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }

        await _devices.DisposeAsync();
        await _arm.DisposeAsync();
        await _machine.DisposeAsync();
        foreach (FakeDevice device in _moreDevices)
        {
            await device.DisposeAsync();
        }

        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task A_run_starts_by_itself_and_ends_when_the_part_is_back()
    {
        HttpClient page = await StartAsync();
        await StartRunAsync();
        await _clock.AdvanceWhenFreeAsync(_end, Cancellation);

        RunEnded end = await _recorder.WaitForAsync<RunEnded>();

        Assert.IsType<RunOutcome.Done>(end.Outcome);
        JsonElement run = await QueryAsync(
            page,
            """
            { run {
              state startedAt error { reason }
              steps { state planned { device from to program start end } }
              parts { name place }
              devices { name vendor model state }
            } }
            """);
        Assert.Equal(
            """
            {"run":{"state":"DONE","startedAt":1,"error":null,"steps":[
            {"state":"DONE","planned":{"device":"arm-2","from":"waiting-1","to":"inspection-1",
            "program":null,"start":1,"end":18}},
            {"state":"DONE","planned":{"device":"inspection-1","from":null,"to":null,
            "program":1,"start":18,"end":38}},
            {"state":"DONE","planned":{"device":"arm-2","from":"inspection-1","to":"waiting-1",
            "program":null,"start":38,"end":55}}],
            "parts":[{"name":"B1","place":"waiting-1"}],
            "devices":[{"name":"arm-2","vendor":"Acme","model":"Arm 1","state":"READY"},
            {"name":"inspection-1","vendor":"Acme","model":"Eye 1","state":"READY"}]}}
            """.ReplaceLineEndings(""),
            run.GetRawText());
    }

    /// <summary>An address with an error looks the same as a device that is off.</summary>
    [Fact]
    public async Task A_device_without_an_answer_gives_one_warning_and_the_run_waits_for_it()
    {
        TaskCompletionSource ready = new();
        _arm.Ready = ready.Task;
        _ = await StartAsync();
        _clock.AdvanceTo(TimeSpan.FromSeconds(1));
        _ = await _recorder.WaitForAsync<DeviceReady>();

        _realTime.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(50, Cancellation);
        Assert.Empty(_recorder.Events.OfType<DeviceSilent>());
        _realTime.Advance(TimeSpan.FromSeconds(1));
        DeviceSilent warning = await _recorder.WaitForAsync<DeviceSilent>();
        _realTime.Advance(TimeSpan.FromMinutes(10));
        await Task.Delay(50, Cancellation);
        Assert.Empty(_recorder.Events.OfType<PlanMade>());
        ready.SetResult();
        _ = await _recorder.WaitForAsync<StepStarted>();
        await _clock.AdvanceWhenFreeAsync(_end, Cancellation);
        _ = await _recorder.WaitForAsync<RunEnded>();

        Assert.Equal(("arm-2", "http://arm-2"), (warning.Device, warning.Address));
        _ = Assert.Single(_recorder.Events.OfType<DeviceSilent>());
    }

    /// <summary>An automatic check has nobody who sees the warning.</summary>
    [Fact]
    public async Task An_automatic_run_ends_when_a_device_does_not_answer_at_the_start()
    {
        _arm.Ready = new TaskCompletionSource().Task;
        _stopsAtEnd = true;
        _ = await StartAsync();
        _clock.AdvanceTo(TimeSpan.FromSeconds(1));
        _ = await _recorder.WaitForAsync<DeviceReady>();

        _realTime.Advance(TimeSpan.FromSeconds(30));
        _ = await _recorder.WaitForAsync<DeviceSilent>();
        _realTime.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(50, Cancellation);
        Assert.Empty(_recorder.Events.OfType<RunEnded>());
        _realTime.Advance(TimeSpan.FromSeconds(1));

        RunEnded end = await _recorder.WaitForAsync<RunEnded>();
        Assert.Equal(
            new RunOutcome.Failed(
                "arm-2",
                "The device arm-2 with the address http://arm-2 did not answer in 60 seconds, so the "
                + "run did not start."),
            end.Outcome);
        Assert.Empty(_arm.Orders);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, 120)]
    public async Task Only_an_automatic_run_has_a_limit_for_the_start_of_the_clock(
        bool stopsAtEnd, int? seconds)
    {
        _stopsAtEnd = stopsAtEnd;

        _ = await StartAsync();

        Assert.Equal(seconds, _clock.StartLimit?.TotalSeconds);
    }

    [Fact]
    public async Task The_page_shows_the_active_step_while_it_runs()
    {
        _arm.HoldOrders();
        HttpClient page = await StartAsync();
        Assert.Equal("WAITING", (await QueryAsync(page, "{ run { state } }"))
            .GetProperty("run").GetProperty("state").GetString());
        _clock.AdvanceTo(TimeSpan.FromSeconds(1));
        _ = await _recorder.WaitForAsync<OrderReported>();

        JsonElement run = (await QueryAsync(
            page,
            "{ run { state steps { state } parts { place } devices { state } } }"))
            .GetProperty("run");

        Assert.Equal(
            """
            {"state":"RUNNING","steps":[{"state":"RUNNING"},{"state":"PLANNED"},{"state":"PLANNED"}],
            "parts":[{"place":"arm-2"}],"devices":[{"state":"BUSY"},{"state":"READY"}]}
            """.ReplaceLineEndings(""),
            run.GetRawText());
    }

    /// <summary>A clock that waits for the scheduler would otherwise stand still without an end.
    /// </summary>
    [Fact]
    public async Task Nothing_holds_the_clock_while_a_device_does_an_order()
    {
        _arm.HoldOrders();
        _ = await StartAsync();
        _clock.AdvanceTo(TimeSpan.FromSeconds(1));
        _ = await _recorder.WaitForAsync<OrderReported>();

        // The scheduler publishes the report a moment before it releases the clock.
        await _clock.WaitUntilFreeAsync(Cancellation);

        Assert.Equal(0, _clock.Holds);
    }

    [Fact]
    public async Task The_page_gets_an_event_for_each_change()
    {
        _arm.HoldOrders();
        HttpClient page = await StartAsync();
        using StreamReader lines = await OpenEventsAsync(page);

        // The run starts only after the page is connected, so the page must get all events.
        Assert.Equal("CONNECTED", await NextEventAsync(lines));
        _clock.AdvanceTo(TimeSpan.FromSeconds(1));
        List<string> events = [];
        while (events.LastOrDefault() != "RUN_ENDED")
        {
            events.Add(await NextEventAsync(lines));
            if (events[^1] == "STEP_STARTED 1")
            {
                _clock.AdvanceTo(_end);
                _arm.Permit();
            }
        }

        Assert.Equal(
            [
                "DEVICE_READY", "DEVICE_READY", "NEW_PLAN", "RUN_STARTED",
                "STEP_STARTED 1", "STEP_ENDED 1",
                "STEP_STARTED 2", "STEP_ENDED 2",
                "STEP_STARTED 3", "STEP_ENDED 3",
                "RUN_ENDED",
            ],
            events);
    }

    [Fact]
    public async Task An_open_page_does_not_delay_the_stop()
    {
        _arm.HoldOrders();
        HttpClient page = await StartAsync();
        using StreamReader lines = await OpenEventsAsync(page);
        Assert.Equal("CONNECTED", await NextEventAsync(lines));

        Task stop = App.StopAsync(Cancellation);

        _ = await Assert.ThrowsAsync<EndOfStreamException>(() => NextEventAsync(lines));
        _arm.Permit();
        await stop;
    }

    [Fact]
    public async Task A_failed_order_ends_the_run_and_the_page_shows_the_device_and_the_reason()
    {
        _machine.End = OrderReport.Failed("The part B1 is not in the machine.");
        HttpClient page = await StartAsync();
        await StartRunAsync();
        await _clock.AdvanceWhenFreeAsync(_end, Cancellation);
        _ = await _recorder.WaitForAsync<RunEnded>();

        JsonElement run = await QueryAsync(
            page, "{ run { state error { device reason } steps { state failure } } }");

        Assert.Equal(
            """
            {"run":{"state":"FAILED",
            "error":{"device":"inspection-1","reason":"The part B1 is not in the machine."},
            "steps":[{"state":"DONE","failure":null},
            {"state":"FAILED","failure":"The part B1 is not in the machine."},
            {"state":"PLANNED","failure":null}]}}
            """.ReplaceLineEndings(""),
            run.GetRawText());
        Assert.Equal(["failed|inspection-1|The part B1 is not in the machine."], ReadRows(
            "SELECT state || '|' || error_device || '|' || error FROM run"));
    }

    [Fact]
    public async Task A_step_that_never_ends_ends_the_run_and_the_page_and_the_saved_run_show_the_reason()
    {
        const string reason =
            "The device inspection-1 did not end step 2 of part B1 in its maximum time of 620 seconds.";
        _machine.HoldOrders();
        HttpClient page = await StartAsync();
        await StartRunAsync();
        await _clock.AdvanceWhenFreeAsync(TimeSpan.FromSeconds(20), Cancellation);
        while (!_recorder.Events.OfType<OrderReported>().Any(report => report.Step.Number == 2))
        {
            await Task.Delay(1, Cancellation);
        }

        await _clock.AdvanceWhenFreeAsync(TimeSpan.FromSeconds(700), Cancellation);
        _ = await _recorder.WaitForAsync<RunEnded>();

        JsonElement run = await QueryAsync(
            page, "{ run { state error { device reason } steps { state failure } } }");
        Assert.Equal(
            $$$"""
            {"run":{"state":"FAILED",
            "error":{"device":"inspection-1","reason":"{{{reason}}}"},
            "steps":[{"state":"DONE","failure":null},
            {"state":"FAILED","failure":"{{{reason}}}"},
            {"state":"PLANNED","failure":null}]}}
            """.ReplaceLineEndings(""),
            run.GetRawText());
        Assert.Equal(
            [$"failed|inspection-1|{reason}"],
            ReadRows("SELECT state || '|' || error_device || '|' || error FROM run"));
        Assert.Equal(
            [$"2|failed|{reason}"],
            ReadRows(
                """
                SELECT concat_ws('|', step, state, failure) FROM order_report WHERE state = 'failed'
                """));
    }

    [Fact]
    public async Task The_run_ends_with_an_error_when_the_clock_is_away()
    {
        _arm.HoldOrders();
        _ = await StartAsync();
        _clock.AdvanceTo(TimeSpan.FromSeconds(1));
        _ = await _recorder.WaitForAsync<StepStarted>();

        _clock.Stop(new ClockEnd("No connection to the clock."));

        RunEnded end = await _recorder.WaitForAsync<RunEnded>();
        Assert.Equal(new RunOutcome.Failed(null, "No connection to the clock."), end.Outcome);
        Assert.Empty(ReadRows("SELECT number FROM device_order WHERE ended_at IS NULL"));
    }

    /// <summary>A clock that stands still for work can know which device it waits for.</summary>
    [Fact]
    public async Task The_error_names_the_device_that_stopped_the_clock()
    {
        _arm.HoldOrders();
        _ = await StartAsync();
        _clock.AdvanceTo(TimeSpan.FromSeconds(1));
        _ = await _recorder.WaitForAsync<StepStarted>();

        _clock.Stop(new ClockEnd("The machine is off.", "inspection-1"));

        RunEnded end = await _recorder.WaitForAsync<RunEnded>();
        Assert.Equal(new RunOutcome.Failed("inspection-1", "The machine is off."), end.Outcome);
    }

    /// <summary>The scheduler gets no time when a device program does not start, so it cannot ask the
    /// device.</summary>
    [Theory]
    [InlineData("inspection-1", "The machine is off. Its address in the factory file is http://inspection-1.")]
    [InlineData("vehicle-7", "The machine is off.")]
    public async Task The_error_before_the_first_time_also_has_the_address_of_the_device(
        string device, string reason)
    {
        _ = await StartAsync();

        _clock.Stop(new ClockEnd("The machine is off.", device));

        RunEnded end = await _recorder.WaitForAsync<RunEnded>();
        Assert.Equal(new RunOutcome.Failed(device, reason), end.Outcome);
    }

    [Fact]
    public async Task The_run_also_ends_when_the_clock_never_shows_the_end_of_an_order()
    {
        _ = await StartAsync();
        await StartRunAsync();
        // The arm says that it ended at 10 seconds. The scheduler then waits for this time.
        await _clock.WaitUntilFreeAsync(Cancellation);

        _clock.Stop(new ClockEnd("No connection to the clock."));

        RunEnded end = await _recorder.WaitForAsync<RunEnded>();
        Assert.Equal(new RunOutcome.Failed(null, "No connection to the clock."), end.Outcome);
        Assert.Empty(_machine.Orders);
        Assert.Equal(["done"], ReadRows("SELECT state FROM device_order"));
    }

    [Fact]
    public async Task A_stop_waits_for_the_active_order_and_saves_the_end_of_the_run()
    {
        _arm.HoldOrders();
        _ = await StartAsync();
        _clock.AdvanceTo(TimeSpan.FromSeconds(1));
        _ = await _recorder.WaitForAsync<StepStarted>();

        Task stop = App.StopAsync(Cancellation);
        await Task.Delay(100, Cancellation);
        Assert.False(stop.IsCompleted);
        _clock.AdvanceTo(_end);
        _arm.Permit();
        await stop;

        Assert.IsType<RunOutcome.Stopped>((await _recorder.WaitForAsync<RunEnded>()).Outcome);
        Assert.Equal(["stopped"], ReadRows("SELECT state FROM run"));
        Assert.Equal(["done"], ReadRows("SELECT state FROM device_order"));
    }

    [Fact]
    public async Task A_stop_does_not_wait_for_the_planner()
    {
        using EndlessOptimizer optimizer = new();
        _optimizer = optimizer;
        _ = await StartAsync();
        _clock.AdvanceTo(TimeSpan.FromSeconds(1));
        await optimizer.Started.WaitAsync(Cancellation);

        await App.StopAsync(Cancellation);

        optimizer.End.Set();
        Assert.IsType<RunOutcome.Stopped>((await _recorder.WaitForAsync<RunEnded>()).Outcome);
        Assert.Empty(_arm.Orders);
    }

    [Fact]
    public async Task The_run_uses_the_start_plan_when_the_optimizer_has_an_error()
    {
        _optimizer = new WrongOptimizer();
        _ = await StartAsync();
        await StartRunAsync();
        await _clock.AdvanceWhenFreeAsync(_end, Cancellation);

        RunEnded end = await _recorder.WaitForAsync<RunEnded>();

        Assert.IsType<RunOutcome.Done>(end.Outcome);
        Assert.Equal(
            ["The part B1 does two steps at the same time."],
            ReadRows("SELECT planner_error FROM plan"));
    }

    [Fact]
    public async Task The_saved_run_has_the_plan_the_orders_and_all_that_is_necessary_to_repeat_it()
    {
        _ = await StartAsync();
        await StartRunAsync();
        await _clock.AdvanceWhenFreeAsync(_end, Cancellation);
        _ = await _recorder.WaitForAsync<RunEnded>();

        Assert.Equal(
            ["run-7|0.1.0+abc|42|test|name: small\n|name: short-steps\n|name: one-part\n|done"],
            ReadRows(
                """
                SELECT concat_ws('|',
                  name, version, seed, clock, factory_file, products_file, scenario_file, state)
                FROM run
                """));
        // For one part, the simple rule has the same plan.
        Assert.Equal(["1|First plan|1.0|54.0|0|0|54.0|0|0"], ReadRows(
            """
            SELECT concat_ws('|',
              number, reason, made_at, total_seconds, late_processes, rejected_parts,
              rule_total_seconds, rule_late_processes, rule_rejected_parts)
            FROM plan
            """));
        Assert.Equal(
            [
                "1|1|B1|arm-2|waiting-1|inspection-1|1.0|18.0",
                "1|2|B1|inspection-1|1|18.0|38.0",
                "1|3|B1|arm-2|inspection-1|waiting-1|38.0|55.0",
            ],
            ReadRows(
                """
                SELECT concat_ws('|',
                  plan, number, part, device, from_place, to_place, program, starts_at, ends_at)
                FROM planned_step ORDER BY number
                """));
        Assert.Equal(
            ["1|1|done|10.0", "2|2|done|20.0", "3|3|done|30.0"],
            ReadRows(
                """
                SELECT concat_ws('|', number, step, state, ended_at) FROM device_order
                ORDER BY number
                """));
        Assert.Equal(
            ["1|running|0.0", "1|done|0.0|10.0", "2|running|10.0"],
            ReadRows(
                """
                SELECT concat_ws('|', device_order, state, accepted_at, ended_at)
                FROM order_report ORDER BY id LIMIT 3
                """));
    }

    /// <summary>An order belongs to the plan that had its step, also when it ends after a new plan.
    /// </summary>
    [Fact]
    public async Task The_saved_run_has_each_plan_with_its_reason()
    {
        _run = _run with
        {
            Places = [.. _run.Places, Example.Place("reject-1", "inspection", PlaceType.Reject)],
        };
        _machine.End = new OrderReport(OrderState.Done, Result: PartResult.Rejected);
        _ = await StartAsync();
        await StartRunAsync();
        await AdvanceToEndAsync();

        Assert.Equal(
            ["1|First plan|54.0|0", "2|The part B1 is rejected.|0"],
            ReadRows(
                """
                SELECT concat_ws('|', number, reason, rule_total_seconds, stopped_by_time) FROM plan
                """));
        Assert.Equal(
            ["1|1|arm-2|inspection-1|done", "1|2|inspection-1|done", "2|4|arm-2|reject-1|done"],
            ReadRows(
                """
                SELECT concat_ws('|', plan, planned_step.number, device, to_place, state)
                FROM device_order
                JOIN planned_step USING (plan)
                WHERE planned_step.number = device_order.step ORDER BY device_order.number
                """));
    }

    [Fact]
    public async Task The_saved_run_has_the_vehicle_the_dock_and_all_tasks_of_a_transport()
    {
        await UseTwoAreasAsync();
        _ = await StartAsync();
        await StartRunAsync();
        await _clock.AdvanceWhenFreeAsync(TimeSpan.FromSeconds(200), Cancellation);

        RunEnded end = await _recorder.WaitForAsync<RunEnded>();

        Assert.IsType<RunOutcome.Done>(end.Outcome);
        Assert.Equal(
            [
                "1|bring_vehicle|machining|inspection", "2|move|rack-1|cnc-1", "3|process|1",
                "4|move|cnc-1", "5|drive|machining|inspection", "6|move|inspection-1",
                "7|release_vehicle|machining|inspection", "8|process|1",
                "9|move|inspection-1|waiting-1",
            ],
            ReadRows(
                """
                SELECT concat_ws('|',
                  number, task, from_place, to_place, program, start_area, end_area)
                FROM planned_step ORDER BY number
                """));
        // All steps of the transport have the number of its first step.
        Assert.Equal(["1|1", "1|5", "1|7"], ReadRows(
            """
            SELECT concat_ws('|', device_order.number, device_order.step)
            FROM device_order JOIN planned_step
              ON planned_step.plan = device_order.plan AND planned_step.number = device_order.step
            WHERE device = 'fleet-1' ORDER BY device_order.step
            """));
        Assert.Equal(
            [
                "1|running|vehicle-1|machining-dock-1|1", "1|done|vehicle-1|machining-dock-1|0",
                "5|running|vehicle-1|inspection-dock-1|1",
                "5|done|vehicle-1|inspection-dock-1|0",
            ],
            ReadRows(
                """
                SELECT concat_ws('|', step, state, vehicle, place, expected_end IS NOT NULL)
                FROM order_report WHERE step IN (1, 5) ORDER BY id
                """));
    }

    [Fact]
    public async Task One_plan_can_be_read_by_its_number()
    {
        HttpClient page = await StartAsync();
        await StartRunAsync();
        await _clock.AdvanceWhenFreeAsync(_end, Cancellation);
        _ = await _recorder.WaitForAsync<RunEnded>();

        JsonElement plans = await QueryAsync(
            page, "{ first: plan(number: 1) { reason } other: plan(number: 9) { reason } }");

        Assert.Equal(
            """{"first":{"reason":"First plan"},"other":null}""", plans.GetRawText());
    }

    /// <summary>The speed of the computer must not change the plans. If the clock goes on while the arm
    /// gets its order, this step is late, and a late step is a reason for one more plan.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(400)]
    public async Task A_spare_part_that_the_page_releases_gets_a_new_plan_and_completes_its_route(
        int millisecondsUntilTheArmAccepts)
    {
        _run = Example.WithSpareParts(Example.Run(parts: 3), "B2", "B3");
        HttpClient page = await StartAsync();
        Assert.Equal(
            """{"part":null,"refusal":"A spare part can come into the factory only during a run."}""",
            await ReleaseAsync(page, "B"));
        TaskCompletionSource accepts = new();
        _arm.Accepts = accepts.Task;
        await StartRunAsync();

        Assert.Equal("""{"part":"B2","refusal":null}""", await ReleaseAsync(page, "B"));
        Task end = AdvanceToEndAsync();
        await Task.Delay(millisecondsUntilTheArmAccepts, Cancellation);
        accepts.SetResult();
        await end;

        Assert.IsType<RunOutcome.Done>(_recorder.Events.OfType<RunEnded>().Single().Outcome);
        JsonElement run = await QueryAsync(
            page, "{ run { plans { number reason } parts { name state } } }");
        Assert.Equal(
            """
            {"run":{"plans":[{"number":1,"reason":"First plan"},
            {"number":2,"reason":"The part B2 arrived."}],
            "parts":[{"name":"B1","state":"COMPLETE"},{"name":"B2","state":"COMPLETE"},
            {"name":"B3","state":"SPARE"}]}}
            """.ReplaceLineEndings(""),
            run.GetRawText());
        Assert.Equal(
            """{"part":null,"refusal":"A spare part can come into the factory only during a run."}""",
            await ReleaseAsync(page, "B"));
    }

    /// <summary>Nothing else can wake the scheduler, because no order is active after the last one.
    /// </summary>
    [Fact]
    public async Task A_spare_part_can_come_during_the_last_step()
    {
        _run = Example.WithSpareParts(Example.Run(parts: 2), "B2");
        _arm.HoldOrders(after: 1);
        HttpClient page = await StartAsync();
        await StartRunAsync();
        await _clock.AdvanceWhenFreeAsync(TimeSpan.FromSeconds(40), Cancellation);
        while (_arm.Orders.Count < 2)
        {
            await Task.Delay(1, Cancellation);
        }

        Assert.Equal("""{"part":"B2","refusal":null}""", await ReleaseAsync(page, "B"));
        _arm.Permit();
        // Nothing holds the clock until the arm continues.
        _ = await _recorder.WaitForAsync<StepEnded>(end => end.Step.Number == 3);
        await AdvanceToEndAsync();

        Assert.IsType<RunOutcome.Done>(_recorder.Events.OfType<RunEnded>().Single().Outcome);
        Assert.Contains(_recorder.Events.OfType<StepEnded>(), end => end.Step.Part == "B2");
    }

    [Fact]
    public async Task The_schema_is_the_one_in_the_api_folder()
    {
        ServiceCollection services = new();
        _ = SchedulerApp.AddGraphQL(services);
        await using ServiceProvider provider = services.BuildServiceProvider();
        IRequestExecutor executor = await provider.GetRequestExecutorAsync(
            cancellationToken: Cancellation);

        string schema = executor.Schema.ToString();

        // This variable updates the file after a change of the API.
        if (Environment.GetEnvironmentVariable("UPDATE_SCHEMA") is string path)
        {
            await File.WriteAllTextAsync(path, schema + "\n", Cancellation);
            return;
        }

        string file = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "schema.graphql"), Cancellation);
        Assert.Equal(file.Trim(), schema.Trim());
    }

    [Fact]
    public async Task A_request_that_is_too_deep_is_an_error()
    {
        HttpClient page = await StartAsync();

        using HttpResponseMessage response = await page.PostAsJsonAsync(
            "/graphql",
            // Only a question about the schema can be so deep.
            new { query = "{ __schema { types { fields { type { fields { type { name } } } } } } }" },
            Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(
            "depth",
            await response.Content.ReadAsStringAsync(Cancellation),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_with_a_foreign_host_name_gets_nothing()
    {
        HttpClient page = await StartAsync();
        using HttpRequestMessage request = new(HttpMethod.Post, "/graphql")
        {
            Content = JsonContent.Create(new { query = "{ run { state } }" }),
        };
        request.Headers.Host = "attacker.example";

        using HttpResponseMessage response = await page.SendAsync(request, Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>A browser sends the address of the page with each request that can change something.
    /// </summary>
    [Theory]
    [InlineData("http://attacker.example", HttpStatusCode.Forbidden)]
    [InlineData("http://localhost:3000", HttpStatusCode.Forbidden)]
    [InlineData("https://localhost", HttpStatusCode.Forbidden)]
    [InlineData("null", HttpStatusCode.Forbidden)]
    [InlineData("http://localhost", HttpStatusCode.OK)]
    public async Task Only_the_own_page_can_use_the_api(string origin, HttpStatusCode status)
    {
        HttpClient page = await StartAsync();
        using HttpRequestMessage request = new(HttpMethod.Post, "/graphql")
        {
            Content = JsonContent.Create(new { query = "{ run { state } }" }),
        };
        request.Headers.Add("Origin", origin);

        using HttpResponseMessage response = await page.SendAsync(request, Cancellation);

        Assert.Equal(status, response.StatusCode);
    }

    /// <summary>A different web site could show the page in a frame, and take the clicks of a person.
    /// </summary>
    [Fact]
    public async Task No_other_page_can_show_the_page_in_a_frame()
    {
        HttpClient page = await StartAsync();

        using HttpResponseMessage response = await page.GetAsync(
            new Uri("/", UriKind.Relative), Cancellation);

        Assert.Equal(
            "frame-ancestors 'none'",
            Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
    }

    private static async Task<string> ReleaseAsync(HttpClient page, string type)
    {
        JsonElement answer = await QueryAsync(
            page, $$"""mutation { releasePart(type: "{{type}}") { part refusal } }""");
        return answer.GetProperty("releasePart").GetRawText();
    }

    /// <summary>Moves the clock in small steps, because the scheduler can wait for a new time after each
    /// one. The time limit only stops a test that would never end.</summary>
    private async Task AdvanceToEndAsync()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        while (!_recorder.Events.OfType<RunEnded>().Any())
        {
            limit.Token.ThrowIfCancellationRequested();
            await _clock.AdvanceWhenFreeAsync(_clock.Now + TimeSpan.FromSeconds(1), limit.Token);
        }
    }

    private WebApplication App => _app ?? throw new InvalidOperationException("Not started.");

    /// <summary>Replaces the factory of the test by one with two areas and vehicles.</summary>
    private async Task UseTwoAreasAsync()
    {
        _run = Example.RunInTwoAreas();
        await _devices.DisposeAsync();
        JumpingClock workTime = new();
        _moreDevices.AddRange(_run.Devices.Select(device => new FakeDevice(device.Name, workTime)));
        _devices = new DeviceSet(
            _run.Arms.ToDictionary(arm => arm.Name, IArm (arm) => Fake(arm)),
            _run.Machines.ToDictionary(machine => machine.Name, IMachine (machine) => Fake(machine)),
            new Dictionary<string, IStorageRobot>(),
            new Dictionary<string, IFleetManager> { ["fleet-1"] = Fake(_run.Fleet!.Manager) });

        FakeDevice Fake(Device device) => _moreDevices.Single(fake => fake.Name == device.Name);
    }

    private async Task StartRunAsync()
    {
        _clock.AdvanceTo(TimeSpan.FromSeconds(1));
        _ = await _recorder.WaitForAsync<StepStarted>();
    }

    private async Task<HttpClient> StartAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        _ = builder.WebHost.UseTestServer();
        _ = builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AllowedHosts"] = "localhost",
            ["Clock"] = "test",
            ["History"] = _folder,
            ["ReadyFile"] = Path.Combine(_folder, "ready"),
            ["StopAtEnd"] = _stopsAtEnd.ToString(),
        });
        SchedulerApp.AddModules(
            builder, _run, _clock, _realTime, _devices, Example.OrderNumbers());
        if (_optimizer is not null)
        {
            _ = builder.Services.AddSingleton(new Planner(_optimizer));
        }

        // The recorder is the last one, so all modules know an event when a test sees it.
        _ = builder.Services.AddSingleton<IRunObserver>(_recorder);
        _app = SchedulerApp.Build(builder);
        await _app.StartAsync(Cancellation);
        Assert.True(File.Exists(Path.Combine(_folder, "ready")));
        return _app.GetTestClient();
    }

    private static async Task<JsonElement> QueryAsync(HttpClient page, string query)
    {
        using HttpResponseMessage response =
            await page.PostAsJsonAsync("/graphql", new { query }, Cancellation);
        JsonElement answer = await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
        Assert.True(answer.TryGetProperty("data", out JsonElement data), answer.GetRawText());
        return data;
    }

    private static async Task<StreamReader> OpenEventsAsync(HttpClient page)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/graphql")
        {
            Content = JsonContent.Create(
                new { query = "subscription { runEvents { kind step } }" }),
        };
        request.Headers.Accept.ParseAdd("text/event-stream");
        HttpResponseMessage response = await page.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, Cancellation);
        return new StreamReader(await response.Content.ReadAsStreamAsync(Cancellation));
    }

    /// <summary>Returns the kind of the next event, and the number of its step.</summary>
    private static async Task<string> NextEventAsync(StreamReader lines)
    {
        while (true)
        {
            string line = await lines.ReadLineAsync(Cancellation)
                ?? throw new EndOfStreamException();
            if (line.StartsWith("data: {", StringComparison.Ordinal))
            {
                JsonElement runEvent = JsonDocument.Parse(line["data: ".Length..]).RootElement
                    .GetProperty("data").GetProperty("runEvents");
                return $"{runEvent.GetProperty("kind")} {runEvent.GetProperty("step")}".Trim();
            }
        }
    }

    /// <summary>Reads the first column of the saved run.</summary>
    private List<string> ReadRows(string constantQuery)
    {
        using SqliteConnection connection = new(
            $"Data Source={Path.Combine(_folder, "run-7.sqlite")};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // Each test gives a constant text.
        command.CommandText = constantQuery;
#pragma warning restore CA2100
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }
}
