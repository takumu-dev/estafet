using Estafet.Scheduler.Execution;
using Estafet.Scheduler.History;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Microsoft.Data.Sqlite;

namespace Estafet.Scheduler.Tests;

/// <summary>The tests of the scheduler program also read the tables. These are the tests of the data for
/// people.</summary>
public sealed class SqliteRunHistoryTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("estafet-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void The_file_shows_the_time_between_two_processes_of_a_part()
    {
        ProcessStep first = Process(1, "A1", "cnc-1", 1);
        ProcessStep other = Process(2, "B1", "cnc-1", 2);
        ProcessStep second = Process(3, "A1", "wash-1", 3);

        List<string> rows = Save(
            [first, other, second],
            [
                // This machine gives its own times, and they are better than those of the reports.
                .. Order(1, first, sentAt: 10, runningAt: 12, endedAt: 43, acceptedAt: 11, deviceEnd: 42),
                .. Order(2, other, sentAt: 44, runningAt: 45, endedAt: 60),
                .. Order(3, second, sentAt: 99, runningAt: 100, endedAt: 160),
            ]);

        Assert.Equal(
            [
                "A1 cnc-1 1 done 11 42 - -",
                "B1 cnc-1 2 done 45 60 - -",
                "A1 wash-1 3 done 100 160 cnc-1 58",
            ],
            rows);
    }

    [Fact]
    public void A_process_that_did_not_end_has_no_end()
    {
        ProcessStep step = Process(1, "A1", "cnc-1", 1);

        List<string> rows = Save([step], [new StepStarted(Seconds(10), 1, step)]);

        Assert.Equal(["A1 cnc-1 1 - 10 - - -"], rows);
    }

    [Fact]
    public void A_process_that_failed_shows_it()
    {
        ProcessStep step = Process(1, "A1", "wash-1", 1);
        OrderReport refused = new(OrderState.Failed, Failure: "There is no part.");

        List<string> rows = Save(
            [step],
            [
                new StepStarted(Seconds(10), 1, step),
                new OrderReported(Seconds(11), 1, step, refused),
                new StepEnded(Seconds(11), 1, step, refused),
            ]);

        Assert.Equal(["A1 wash-1 1 failed 11 11 - -"], rows);
    }

    [Fact]
    public void The_file_compares_the_plan_with_the_simple_rule()
    {
        using (SqliteRunHistory history = new(_folder, Example.Run(), "simulated"))
        {
            history.Observe(new PlanMade(
                Seconds(1),
                new Plan(1, "start", Seconds(1), []),
                new PlanQuality(Rejected: 2, Late: 3, Seconds(400)),
                new PlanQuality(Rejected: 5, Late: 6, Seconds(700)),
                "One step is wrong."));
        }

        Assert.Equal(
            ["400 3 2 700 6 5 One step is wrong."],
            ReadRows(
                """
                SELECT total_seconds, late_processes, rejected_parts, rule_total_seconds,
                  rule_late_processes, rule_rejected_parts, planner_error
                FROM plan
                """));
    }

    /// <summary>The same run can get different plans the next time, so people must see it.</summary>
    [Fact]
    public void The_file_shows_each_search_that_needed_too_much_time()
    {
        using (SqliteRunHistory history = new(_folder, Example.Run(), "simulated"))
        {
            history.Observe(new PlanMade(
                Seconds(1),
                new Plan(1, "start", Seconds(1), []),
                new PlanQuality(Rejected: 0, Late: 0, Seconds(400)),
                SimpleRule: null,
                StoppedByTime: true));
            history.Observe(new PlanMissed(Seconds(30), "The search needed more than 2 seconds."));
        }

        Assert.Equal(["1 1"], ReadRows("SELECT number, stopped_by_time FROM plan"));
        Assert.Equal(
            ["30 The search needed more than 2 seconds."],
            ReadRows("SELECT missed_at, reason FROM missed_plan"));
    }

    /// <summary>A person can release a part at any time, so the scenario file does not have this time.
    /// </summary>
    [Fact]
    public void The_file_shows_when_each_new_part_arrived()
    {
        using (SqliteRunHistory history = new(_folder, Example.Run(), "simulated"))
        {
            history.Observe(new PartArrived(Seconds(30.5), "B2"));
        }

        Assert.Equal(["B2 30.5"], ReadRows("SELECT part, arrived_at FROM part_arrival"));
    }

    private static TimeSpan Seconds(double seconds) => TimeSpan.FromSeconds(seconds);

    private static ProcessStep Process(int number, string part, string machine, int program) =>
        new(number, part, machine, Seconds(0), Seconds(1), program);

    private static RunEvent[] Order(
        int number,
        ProcessStep step,
        double sentAt,
        double runningAt,
        double endedAt,
        double? acceptedAt = null,
        double? deviceEnd = null)
    {
        TimeSpan? accepted = acceptedAt is double time ? Seconds(time) : null;
        OrderReport done = new(
            OrderState.Done, accepted, deviceEnd is double end ? Seconds(end) : null);
        return
        [
            new StepStarted(Seconds(sentAt), number, step),
            new OrderReported(
                Seconds(runningAt), number, step, new OrderReport(OrderState.Running, accepted)),
            new OrderReported(Seconds(endedAt), number, step, done),
            new StepEnded(Seconds(endedAt), number, step, done),
        ];
    }

    /// <summary>Saves the events, and returns the rows of the view in the order of their start.</summary>
    private List<string> Save(PlannedStep[] steps, RunEvent[] events)
    {
        using (SqliteRunHistory history = new(_folder, Example.Run(), "simulated"))
        {
            PlanQuality quality = new(0, 0, Seconds(0));
            history.Observe(new PlanMade(
                Seconds(0), new Plan(1, "start", Seconds(0), steps), quality, quality));
            foreach (RunEvent runEvent in events)
            {
                history.Observe(runEvent);
            }
        }

        return ReadRows(
            """
            SELECT part, device, program, state, started_at, ended_at, previous_device,
              seconds_since_previous
            FROM process ORDER BY started_at
            """);
    }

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
            rows.Add(string.Join(' ', Enumerable.Range(0, reader.FieldCount).Select(
                column => reader.IsDBNull(column) ? "-" : reader.GetValue(column))));
        }

        return rows;
    }
}
