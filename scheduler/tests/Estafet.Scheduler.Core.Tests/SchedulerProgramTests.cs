using Estafet.Scheduler.Clocks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

/// <summary>The full program with test devices. This project has no simulation of a factory.</summary>
public sealed class SchedulerProgramTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("estafet-").FullName;
    private readonly FakeArmPlugin _arms = new("arm-grpc", "Ostrimek", "T6");
    private readonly FakeMachinePlugin _machines = new("inspection", "Okulavo", "S2");
    private readonly FakeTimeProvider _realTime = new();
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

    [Fact]
    public async Task An_unknown_clock_stops_the_start_with_one_sentence()
    {
        TextWriter before = Console.Error;
        await using StringWriter errors = new();
        try
        {
            Console.SetError(errors);

            Assert.Equal(1, await StartAsync("sun"));

            Assert.Equal(
                "The settings are not valid: There is no clock \"sun\", only real.",
                errors.ToString().Trim());
        }
        finally
        {
            Console.SetError(before);
        }
    }

    /// <summary>Starts the program, waits until the part is back, and stops the program.</summary>
    private async Task CompleteRunAsync(CancellationToken cancellation)
    {
        Task<int> program = StartAsync("real");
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

    private Task<int> StartAsync(string clock)
    {
        _stop.Dispose();
        _stop = new();
        _starts++;
        _ = Directory.CreateDirectory(History);
        File.Delete(ReadyFile);
        return SchedulerProgram.RunAsync(
            [
                $"--RunFile={Example.RunFilePath}",
                $"--History={History}",
                $"--ReadyFile={ReadyFile}",
                $"--Clock={clock}",
                "--urls=http://127.0.0.1:0",
            ],
            [_arms, _machines],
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
