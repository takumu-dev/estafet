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
          products_file TEXT NOT NULL,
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
          made_at REAL NOT NULL,
          total_seconds REAL NOT NULL,
          late_processes INTEGER NOT NULL,
          rejected_parts INTEGER NOT NULL,
          -- What the simple rule would do, first come and first served. It is only for the comparison.
          -- Only the first plan has it.
          rule_total_seconds REAL,
          rule_late_processes INTEGER,
          rule_rejected_parts INTEGER,
          -- What was wrong in another plan that the planner made and did not use.
          planner_error TEXT,
          -- 1 if the computer was too slow for the full search. The same run can then get a different
          -- plan the next time.
          stopped_by_time INTEGER NOT NULL
        ) STRICT;
        -- Each time when the run needed a new plan and the old one continued.
        CREATE TABLE missed_plan (
          missed_at REAL NOT NULL,
          reason TEXT NOT NULL
        ) STRICT;
        -- The parts that came during the run, also the spare parts that a person released.
        CREATE TABLE part_arrival (
          part TEXT PRIMARY KEY,
          arrived_at REAL NOT NULL
        ) STRICT;
        -- The steps of a plan that did not start before it. Each number is unique in the run.
        CREATE TABLE planned_step (
          plan INTEGER NOT NULL REFERENCES plan (number),
          number INTEGER NOT NULL,
          part TEXT NOT NULL,
          device TEXT NOT NULL,
          task TEXT NOT NULL,
          from_place TEXT,
          to_place TEXT,
          program INTEGER,
          start_area TEXT,
          end_area TEXT,
          starts_at REAL NOT NULL,
          ends_at REAL NOT NULL,
          PRIMARY KEY (plan, number)
        ) STRICT;
        CREATE TABLE device_order (
          number INTEGER NOT NULL,
          plan INTEGER NOT NULL,
          step INTEGER NOT NULL,
          sent_at REAL NOT NULL,
          ended_at REAL,
          state TEXT,
          -- All steps of a transport have the same number.
          PRIMARY KEY (number, plan, step),
          FOREIGN KEY (plan, step) REFERENCES planned_step (plan, number)
        ) STRICT;
        CREATE TABLE order_report (
          id INTEGER PRIMARY KEY,
          device_order INTEGER NOT NULL,
          plan INTEGER NOT NULL,
          step INTEGER NOT NULL,
          reported_at REAL NOT NULL,
          state TEXT NOT NULL,
          accepted_at REAL,
          ended_at REAL,
          detail TEXT,
          failure TEXT,
          result TEXT,
          expected_end REAL,
          vehicle TEXT,
          place TEXT,
          FOREIGN KEY (device_order, plan, step) REFERENCES device_order (number, plan, step)
        ) STRICT;
        -- Each process of a part, and the time after the end of its process before. The times of the
        -- machine are the best ones, but some machines give none. A process without a state did not
        -- end, and a failed one also has a line.
        CREATE VIEW process AS
          WITH known AS (
            SELECT
              planned_step.part,
              planned_step.device,
              planned_step.program,
              device_order.state,
              COALESCE(
                MIN(order_report.accepted_at), MIN(order_report.reported_at), device_order.sent_at
              ) AS started_at,
              COALESCE(MAX(order_report.ended_at), device_order.ended_at) AS ended_at
            FROM device_order
            JOIN planned_step
              ON planned_step.plan = device_order.plan AND planned_step.number = device_order.step
            LEFT JOIN order_report ON order_report.device_order = device_order.number
            WHERE planned_step.task = 'process'
            GROUP BY device_order.number
          )
          SELECT
            *,
            LAG(device) OVER steps AS previous_device,
            started_at - LAG(ended_at) OVER steps AS seconds_since_previous
          FROM known
          WINDOW steps AS (PARTITION BY part ORDER BY started_at);
        """;

    private readonly SqliteConnection _connection;

    /// <summary>The plan of each step. An order of an earlier plan can end after a new plan.</summary>
    private readonly Dictionary<int, int> _plans = [];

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
              (name, version, seed, factory, scenario, clock, factory_file, products_file,
              scenario_file, state)
            VALUES
              ($name, $version, $seed, $factory, $scenario, $clock, $factory_file, $products_file,
              $scenario_file, 'waiting')
            """,
            ("$name", run.Run),
            ("$version", run.Version),
            ("$seed", run.Seed),
            ("$factory", run.Factory),
            ("$scenario", run.Scenario),
            ("$clock", clock),
            ("$factory_file", run.FactoryFile),
            ("$products_file", run.ProductsFile),
            ("$scenario_file", run.ScenarioFile));
    }

    public void Observe(RunEvent runEvent)
    {
        switch (runEvent)
        {
            case PlanMade planMade:
                SavePlan(planMade);
                break;
            case PlanMissed(TimeSpan time, string reason):
                Write(
                    "INSERT INTO missed_plan (missed_at, reason) VALUES ($time, $reason)",
                    ("$time", time),
                    ("$reason", reason));
                break;
            case PartArrived(TimeSpan time, string part):
                Write(
                    "INSERT INTO part_arrival (part, arrived_at) VALUES ($part, $time)",
                    ("$part", part),
                    ("$time", time));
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
                    ("$plan", _plans[step.Number]),
                    ("$step", step.Number),
                    ("$time", time));
                break;
            case OrderReported(TimeSpan time, int order, PlannedStep step, OrderReport report):
                SaveReport(time, order, step, report);
                break;
            case StepEnded(TimeSpan time, int order, PlannedStep step, OrderReport report):
                Write(
                    """
                    UPDATE device_order SET ended_at = $time, state = $state
                    WHERE number = $number AND plan = $plan AND step = $step
                    """,
                    ("$time", time),
                    ("$state", Name(report.State)),
                    ("$number", order),
                    ("$plan", _plans[step.Number]),
                    ("$step", step.Number));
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

    private static string TaskOf(PlannedStep step) => step switch
    {
        MoveStep => "move",
        ProcessStep => "process",
        StorageStep { Task: StorageTask.Store } => "store",
        StorageStep { Task: StorageTask.Retrieve } => "retrieve",
        TransportStep { Task: TransportTask.BringVehicle } => "bring_vehicle",
        TransportStep { Task: TransportTask.Drive } => "drive",
        TransportStep { Task: TransportTask.ReleaseVehicle } => "release_vehicle",
        _ => throw new NotSupportedException($"The history does not know the step {step}."),
    };

    private static string Name(PartResult result) =>
        result is PartResult.Accepted ? "accepted" : "rejected";

    private void SavePlan(PlanMade planMade)
    {
        (_, Plan plan, PlanQuality quality, PlanQuality? rule, string? error, bool stoppedByTime) =
            planMade;
        using SqliteTransaction transaction = _connection.BeginTransaction();
        Write(
            """
            INSERT INTO plan
              (number, reason, made_at, total_seconds, late_processes, rejected_parts,
              rule_total_seconds, rule_late_processes, rule_rejected_parts, planner_error,
              stopped_by_time)
            VALUES
              ($number, $reason, $time, $total, $late, $rejected, $rule_total, $rule_late,
              $rule_rejected, $error, $stopped_by_time)
            """,
            ("$number", plan.Number),
            ("$reason", plan.Reason),
            ("$time", plan.MadeAt),
            ("$total", quality.TotalTime),
            ("$late", quality.Late),
            ("$rejected", quality.Rejected),
            ("$rule_total", rule?.TotalTime),
            ("$rule_late", rule?.Late),
            ("$rule_rejected", rule?.Rejected),
            ("$error", error),
            ("$stopped_by_time", stoppedByTime ? 1 : 0));
        foreach (PlannedStep step in plan.Steps)
        {
            _plans.Add(step.Number, plan.Number);
            var carry = step as CarryStep;
            var transport = step as TransportStep;
            Write(
                """
                INSERT INTO planned_step
                  (plan, number, part, device, task, from_place, to_place, program, start_area,
                  end_area, starts_at, ends_at)
                VALUES
                  ($plan, $number, $part, $device, $task, $from, $to, $program, $start_area,
                  $end_area, $start, $end)
                """,
                ("$plan", plan.Number),
                ("$number", step.Number),
                ("$part", step.Part),
                ("$device", step.Device),
                ("$task", TaskOf(step)),
                ("$from", carry?.From),
                ("$to", carry?.To),
                ("$program", (step as ProcessStep)?.Program),
                ("$start_area", transport?.StartArea),
                ("$end_area", transport?.EndArea),
                ("$start", step.Start),
                ("$end", step.End));
        }

        transaction.Commit();
    }

    private void SaveReport(TimeSpan time, int order, PlannedStep step, OrderReport report) =>
        Write(
            """
            INSERT INTO order_report
              (device_order, plan, step, reported_at, state, accepted_at, ended_at, detail, failure,
              result, expected_end, vehicle, place)
            VALUES
              ($order, $plan, $step, $time, $state, $accepted, $ended, $detail, $failure,
              $result, $expected, $vehicle, $place)
            """,
            ("$order", order),
            ("$plan", _plans[step.Number]),
            ("$step", step.Number),
            ("$time", time),
            ("$state", Name(report.State)),
            ("$accepted", report.AcceptedAt),
            ("$ended", report.EndedAt),
            ("$detail", report.Detail),
            ("$failure", report.Failure),
            ("$result", report.Result is PartResult result ? Name(result) : null),
            ("$expected", report.ExpectedEnd),
            ("$vehicle", report.Vehicle),
            ("$place", report.Place));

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
