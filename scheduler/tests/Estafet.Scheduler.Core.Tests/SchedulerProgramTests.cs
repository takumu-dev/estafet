using System.Diagnostics;
using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Plugins;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

/// <summary>The full program with test devices. This project has no simulation of a factory.</summary>
public sealed class SchedulerProgramTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("estafet-").FullName;
    private readonly FakeArmPlugin _arms = new("ostrimek", "Ostrimek", "T6");
    private readonly FakeMachinePlugin _machines = new("okulavo", "Okulavo", "S2");
    private FakeTimeProvider _realTime = new();
    private CancellationTokenSource _stop = new();
    private int _starts;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>The history of the last start.</summary>
    private string History => Path.Combine(_folder, $"history-{_starts}");

    private string ReadyFile => Path.Combine(_folder, "ready");

    public void Dispose()
    {
        _stop.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task A_stop_closes_the_connections_to_the_devices()
    {
        Task<int> program = StartAsync("real");
        await WaitUntilReadyAsync(program);
        FakeDevice[] devices = [.. _arms.Devices, .. _machines.Devices];
        Assert.Equal([false, false], devices.Select(device => device.IsClosed));

        await StopAsync(program);

        Assert.Equal([true, true], devices.Select(device => device.IsClosed));
    }

    /// <summary>The time limit only stops a test that would never end.</summary>
    [Fact(Timeout = 60_000)]
    public async Task With_the_real_clock_a_run_needs_no_program_but_the_devices()
    {
        // A real device was on before the scheduler started.
        _arms.ClockStart = _machines.ClockStart = TimeSpan.FromHours(1);

        await CompleteRunAsync(TestContext.Current.CancellationToken);

        Assert.Equal("real", Read("SELECT clock FROM run"));
        // Each of the three orders needs 10 seconds on the clock of the run.
        Assert.Equal("3", Read(
            "SELECT CAST(count(*) AS TEXT) FROM device_order WHERE ended_at - sent_at >= 10"));
        Assert.Equal("0", Read(
            """
            SELECT CAST(count(*) AS TEXT) FROM device_order, run
            WHERE device_order.ended_at > run.ended_at
            """));
    }

    /// <summary>A device does an order number only once, and a real device stays on after a run.
    /// </summary>
    [Fact(Timeout = 60_000)]
    public async Task Devices_that_stay_on_do_all_orders_of_the_next_run_too()
    {
        await CompleteRunAsync(TestContext.Current.CancellationToken);
        await CompleteRunAsync(TestContext.Current.CancellationToken);

        Assert.Equal([2, 2], _arms.Devices.Select(arm => arm.Orders.Count));
        Assert.Equal([1, 1], _machines.Devices.Select(machine => machine.Orders.Count));
    }

    /// <summary>A fast run has more orders than real seconds. For the numbers, this is the same as a
    /// second run at the same time.</summary>
    [Fact(Timeout = 60_000)]
    public async Task A_file_keeps_the_order_numbers_unique_when_two_runs_have_the_same_time()
    {
        string file = $"--OrderNumbers={Path.Combine(_folder, "numbers")}";
        await CompleteRunAsync(TestContext.Current.CancellationToken, file);
        _realTime = new();

        await CompleteRunAsync(TestContext.Current.CancellationToken, file);

        Assert.Equal([2, 2], _arms.Devices.Select(arm => arm.Orders.Count));
    }

    [Fact]
    public async Task A_folder_that_is_not_there_stops_the_start_before_the_run()
    {
        string errors = await ReadErrorsAsync(
            () => StartAsync("real", $"--OrderNumbers={_folder}/moon/numbers"));

        Assert.StartsWith(
            $"The settings are not valid: OrderNumbers: The file {_folder}/moon/numbers cannot keep "
            + "the order numbers: ",
            errors,
            StringComparison.Ordinal);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(OrderState.Done, 0)]
    [InlineData(OrderState.Failed, 1)]
    public async Task The_program_stops_after_the_run_and_its_exit_code_shows_the_result(
        OrderState end, int exitCode)
    {
        _arms.End = new OrderReport(end);

        Task<int> program = StartAsync("real", "--StopAtEnd=true");

        Assert.Equal(
            exitCode, await RunToEndAsync(program, TestContext.Current.CancellationToken));
    }

    /// <summary>For the scheduler, a type of machine is only a name in the run file.</summary>
    [Fact(Timeout = 60_000)]
    public async Task A_factory_with_invented_types_of_machines_completes_its_run()
    {
        Task<int> program = StartAsync(
            Example.RunFileWithInventedMachinesPath,
            [new FakeArmPlugin(), new FakeMachinePlugin(model: "Machine 1"), new FakeFleetPlugin()],
            "real",
            "--StopAtEnd=true");

        Assert.Equal(0, await RunToEndAsync(program, TestContext.Current.CancellationToken));

        Assert.Equal("done", ReadRun());
        // The two parts do not wait for each other, so only the order of each part is fixed.
        Assert.Equal(
            "X1 oven-1 1, X1 scale-1 2, Y1 scale-1 1",
            Read(
                """
                SELECT group_concat(
                    concat_ws(' ', part, device, program), ', ' ORDER BY part, started_at)
                FROM process WHERE state = 'done'
                """));
    }

    [Fact(Timeout = 60_000)]
    public async Task One_plugin_for_an_arm_and_a_machine_of_the_same_vendor_completes_a_run()
    {
        FakeVendorPlugin acme = new();
        string file = await WriteRunFileAsync(
            ("\"ostrimek\"", "\"acme\""), ("\"Ostrimek\"", "\"Acme\""), ("\"T6\"", "\"Arm 1\""),
            ("\"okulavo\"", "\"acme\""), ("\"Okulavo\"", "\"Acme\""), ("\"S2\"", "\"Eye 1\""));

        Task<int> program = StartAsync(file, [acme], "real", "--StopAtEnd=true");

        Assert.Equal(0, await RunToEndAsync(program, TestContext.Current.CancellationToken));
        Assert.Equal("done", ReadRun());
        Assert.Equal(
            ["arm-2 2", "inspection-1 1"],
            acme.Devices.Select(device => $"{device.Name} {device.Orders.Count}"));
    }

    /// <summary>The scheduler has no reference to this plugin. It finds the published files, also
    /// the one in machine code.</summary>
    [Fact(Timeout = 60_000)]
    public async Task A_plugin_from_the_plugin_folder_completes_a_run()
    {
        string plugins = Path.Combine(AppContext.BaseDirectory, "plugins");
        string file = await WriteRunFileAsync(
            ("\"okulavo\"", "\"acme\""), ("\"Okulavo\"", "\"Acme\""), ("\"S2\"", "\"Eye 1\""));

        Task<int> program = StartAsync(
            file, [_arms], "real", "--StopAtEnd=true",
            $"--Plugins={plugins}");

        Assert.Equal(0, await RunToEndAsync(program, TestContext.Current.CancellationToken));
        Assert.Equal("done", ReadRun());
        // The scheduler has its own copy of this library, and the plugin must not use it.
        using var process = Process.GetCurrentProcess();
        Assert.Contains(
            process.Modules.Cast<ProcessModule>(),
            module => module.FileName.StartsWith(
                    Path.Combine(plugins, "acme"), StringComparison.Ordinal)
                && module.ModuleName.Contains("e_sqlite3", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_plugin_that_cannot_be_used_stops_the_start()
    {
        _ = Directory.CreateDirectory(Path.Combine(_folder, "plugins", "okulavo"));

        string errors = await ReadErrorsAsync(
            () => StartAsync("real", $"--Plugins={Path.Combine(_folder, "plugins")}"));

        Assert.StartsWith(
            "There are two plugins with the name okulavo", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_clock_stops_the_start_with_one_sentence()
    {
        string errors = await ReadErrorsAsync(() => StartAsync("sun"));

        Assert.Equal("The settings are not valid: There is no clock \"sun\", only real.", errors);
    }

    /// <summary>Writes the example with some changes.</summary>
    private async Task<string> WriteRunFileAsync(params (string Old, string Changed)[] changes)
    {
        string text = await File.ReadAllTextAsync(Example.RunFilePath, Cancellation);
        string file = Path.Combine(_folder, "run.json");
        await File.WriteAllTextAsync(
            file,
            changes.Aggregate(text, (current, change) =>
                current.Replace(change.Old, change.Changed, StringComparison.Ordinal)),
            Cancellation);
        return file;
    }

    /// <summary>Returns the error text of a start that must fail.</summary>
    private static async Task<string> ReadErrorsAsync(Func<Task<int>> start)
    {
        TextWriter before = Console.Error;
        await using StringWriter errors = new();
        try
        {
            Console.SetError(errors);
            Assert.Equal(1, await start());
            return errors.ToString().Trim();
        }
        finally
        {
            Console.SetError(before);
        }
    }

    /// <summary>Starts the program, waits until the part is back, and stops the program.</summary>
    private async Task CompleteRunAsync(CancellationToken cancellation, params string[] more)
    {
        Task<int> program = StartAsync("real", more);
        await WaitUntilReadyAsync(program);
        while (ReadRun() is "waiting" or "running")
        {
            Assert.False(program.IsCompleted, "The program ended too early.");
            _realTime.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5, cancellation);
        }

        Assert.Equal("done", ReadRun());
        await StopAsync(program);
    }

    /// <summary>Moves the time until a program with the setting <c>StopAtEnd</c> stops.</summary>
    private async Task<int> RunToEndAsync(Task<int> program, CancellationToken cancellation)
    {
        while (!program.IsCompleted)
        {
            _realTime.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5, cancellation);
        }

        return await program;
    }

    private Task<int> StartAsync(string clock, params string[] more) =>
        StartAsync(Example.RunFilePath, [_arms, _machines], clock, more);

    private Task<int> StartAsync(
        string runFile, IReadOnlyList<IDevicePlugin> plugins, string clock, params string[] more)
    {
        _stop.Dispose();
        _stop = new();
        _starts++;
        _ = Directory.CreateDirectory(History);
        File.Delete(ReadyFile);
        return SchedulerProgram.RunAsync(
            [
                $"--RunFile={runFile}",
                $"--History={History}",
                $"--ReadyFile={ReadyFile}",
                $"--Clock={clock}",
                "--urls=http://127.0.0.1:0",
                .. more,
            ],
            plugins,
            [RealClock.Option],
            _realTime,
            _stop.Token);
    }

    private async Task StopAsync(Task<int> program)
    {
        await _stop.CancelAsync();
        Assert.Equal(0, await program.WaitAsync(TimeSpan.FromSeconds(10), Cancellation));
    }

    private async Task WaitUntilReadyAsync(Task program)
    {
        while (!File.Exists(ReadyFile))
        {
            Assert.False(program.IsCompleted, "The program ended too early.");
            await Task.Delay(10, Cancellation);
        }
    }

    private string ReadRun() => Read("SELECT state FROM run");

    /// <summary>Reads one value of the saved run.</summary>
    private string Read(string constantQuery)
    {
        string file = Directory.GetFiles(History, "*.sqlite").Single();
        using SqliteConnection connection = new($"Data Source={file};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // Each test gives a constant text.
        command.CommandText = constantQuery;
#pragma warning restore CA2100
        return Assert.IsType<string>(command.ExecuteScalar());
    }
}
