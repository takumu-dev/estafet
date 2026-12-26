using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;
using Microsoft.Data.Sqlite;

namespace Estafet.Scheduler.History;

/// <summary>
/// Saves a run in a SQLite file. All times are in seconds on the clock of the run. The file also has
/// all that is necessary to do the run again.
/// </summary>
internal sealed class SqliteRunHistory : IRunObserver, IDisposable
{
    private const string _tables = """
        CREATE TABLE run (
          name TEXT PRIMARY KEY,
          version TEXT NOT NULL,
          seed INTEGER NOT NULL,
          factory TEXT NOT NULL,
          scenario TEXT NOT NULL,
          clock TEXT NOT NULL,
          factory_file TEXT NOT NULL,
          scenario_file TEXT NOT NULL,
          state TEXT NOT NULL,
          started_at REAL,
          ended_at REAL,
          error_device TEXT,
          error TEXT
        ) STRICT;
        CREATE TABLE plan (
          number INTEGER PRIMARY KEY,
          reason TEXT NOT NULL,
          made_at REAL NOT NULL
        ) STRICT;
        CREATE TABLE planned_step (
          plan INTEGER NOT NULL REFERENCES plan (number),
          number INTEGER NOT NULL,
          part TEXT NOT NULL,
          device TEXT NOT NULL,
          from_place TEXT,
          to_place TEXT,
          program INTEGER,
          starts_at REAL NOT NULL,
          ends_at REAL NOT NULL,
          PRIMARY KEY (plan, number)
        ) STRICT;
        CREATE TABLE device_order (
          number INTEGER PRIMARY KEY,
          plan INTEGER NOT NULL,
          step INTEGER NOT NULL,
          sent_at REAL NOT NULL,
          ended_at REAL,
          state TEXT,
          FOREIGN KEY (plan, step) REFERENCES planned_step (plan, number)
        ) STRICT;
        CREATE TABLE order_report (
          id INTEGER PRIMARY KEY,
          device_order INTEGER NOT NULL REFERENCES device_order (number),
          reported_at REAL NOT NULL,
          state TEXT NOT NULL,
          accepted_at REAL,
          ended_at REAL,
          detail TEXT,
          failure TEXT,
          result TEXT
        ) STRICT;
        """;

    private readonly SqliteConnection _connection;
    private int _plan;

    /// <summary>Makes a new file with the name of the run.</summary>
    /// <param name="folder">The folder for the file.</param>
    /// <param name="run">The run.</param>
    /// <param name="clock">The name of the clock that the run uses.</param>
    public SqliteRunHistory(string folder, RunFile run, string clock)
    {
        _ = Directory.CreateDirectory(folder);
        SqliteConnectionStringBuilder address = new()
        {
            DataSource = System.IO.Path.Combine(folder, $"{run.Run}.sqlite"),
            Pooling = false,
        };
        _connection = new SqliteConnection(address.ToString());
        _connection.Open();
        Write(_tables);
        Write(
            """
            INSERT INTO run
              (name, version, seed, factory, scenario, clock, factory_file, scenario_file, state)
            VALUES
              ($name, $version, $seed, $factory, $scenario, $clock, $factory_file, $scenario_file,
              'waiting')
            """,
            ("$name", run.Run),
            ("$version", run.Version),
            ("$seed", run.Seed),
            ("$factory", run.Factory),
            ("$scenario", run.Scenario),
            ("$clock", clock),
            ("$factory_file", run.FactoryFile),
            ("$scenario_file", run.ScenarioFile));
    }

    public void Observe(RunEvent runEvent)
    {
        switch (runEvent)
        {
            case PlanMade(_, Plan plan):
                SavePlan(plan);
                break;
            case RunStarted(TimeSpan time):
                Write("UPDATE run SET state = 'running', started_at = $time", ("$time", time));
                break;
            case StepStarted(TimeSpan time, int order, PlannedStep step):
                Write(
                    """
                    INSERT INTO device_order (number, plan, step, sent_at)
                    VALUES ($number, $plan, $step, $time)
                    """,
                    ("$number", order),
                    ("$plan", _plan),
                    ("$step", step.Number),
                    ("$time", time));
                break;
            case OrderReported(TimeSpan time, int order, _, OrderReport report):
                SaveReport(time, order, report);
                break;
            case StepEnded(TimeSpan time, int order, _, OrderReport report):
                Write(
                    "UPDATE device_order SET ended_at = $time, state = $state WHERE number = $number",
                    ("$time", time),
                    ("$state", Name(report.State)),
                    ("$number", order));
                break;
            case RunEnded(TimeSpan time, RunOutcome outcome):
                var failed = outcome as RunOutcome.Failed;
                Write(
                    """
                    UPDATE run
                    SET state = $state, ended_at = $time, error_device = $device, error = $error
                    """,
                    ("$state", Name(outcome)),
                    ("$time", time),
                    ("$device", failed?.Device),
                    ("$error", failed?.Reason));
                break;
            default:
                // The history does not need the other events.
                break;
        }
    }

    public void Dispose() => _connection.Dispose();

    private static string Name(RunOutcome outcome) => outcome switch
    {
        RunOutcome.Done => "done",
        RunOutcome.Stopped => "stopped",
        _ => "failed",
    };

    private static string Name(OrderState state) => state switch
    {
        OrderState.Accepted => "accepted",
        OrderState.Running => "running",
        OrderState.Done => "done",
        _ => "failed",
    };

    private static string Name(PartResult result) =>
        result is PartResult.Accepted ? "accepted" : "rejected";

    private void SavePlan(Plan plan)
    {
        _plan = plan.Number;
        using SqliteTransaction transaction = _connection.BeginTransaction();
        Write(
            "INSERT INTO plan (number, reason, made_at) VALUES ($number, $reason, $time)",
            ("$number", plan.Number),
            ("$reason", plan.Reason),
            ("$time", plan.MadeAt));
        foreach (PlannedStep step in plan.Steps)
        {
            var move = step as MoveStep;
            Write(
                """
                INSERT INTO planned_step
                  (plan, number, part, device, from_place, to_place, program, starts_at, ends_at)
                VALUES ($plan, $number, $part, $device, $from, $to, $program, $start, $end)
                """,
                ("$plan", plan.Number),
                ("$number", step.Number),
                ("$part", step.Part),
                ("$device", step.Device),
                ("$from", move?.From),
                ("$to", move?.To),
                ("$program", (step as ProcessStep)?.Program),
                ("$start", step.Start),
                ("$end", step.End));
        }

        transaction.Commit();
    }

    private void SaveReport(TimeSpan time, int order, OrderReport report) =>
        Write(
            """
            INSERT INTO order_report
              (device_order, reported_at, state, accepted_at, ended_at, detail, failure, result)
            VALUES ($order, $time, $state, $accepted, $ended, $detail, $failure, $result)
            """,
            ("$order", order),
            ("$time", time),
            ("$state", Name(report.State)),
            ("$accepted", report.AcceptedAt),
            ("$ended", report.EndedAt),
            ("$detail", report.Detail),
            ("$failure", report.Failure),
            ("$result", report.Result is PartResult result ? Name(result) : null));

    /// <summary>The text of a command is always a constant, and all data goes into parameters.
    /// </summary>
    private void Write(string constantCommand, params ReadOnlySpan<(string Name, object? Value)> values)
    {
        using SqliteCommand command = _connection.CreateCommand();
#pragma warning disable CA2100 // Each caller in this class gives a constant text.
        command.CommandText = constantCommand;
#pragma warning restore CA2100
        foreach ((string name, object? value) in values)
        {
            _ = command.Parameters.AddWithValue(name, value switch
            {
                null => DBNull.Value,
                TimeSpan time => time.TotalSeconds,
                _ => value,
            });
        }

        _ = command.ExecuteNonQuery();
    }
}
