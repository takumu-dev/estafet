using System.Text.Json.Nodes;
using Estafet.Scheduler.Logs;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

public sealed class JsonLineFormatterTests
{
    [Fact]
    public void A_line_about_an_order_has_the_run_the_part_and_the_order()
    {
        KeyValuePair<string, object?>[] fields = [new("Part", "B1"), new("Order", 7)];

        var line = JsonNode.Parse(Write(fields, new TimeoutException("Too late.")));

        Assert.Equal("2026-01-02T03:04:05.000Z", (string?)line?["time"]);
        Assert.Equal("warning", (string?)line?["level"]);
        Assert.Equal("scheduler", (string?)line?["program"]);
        Assert.Equal("run-7", (string?)line?["run"]);
        Assert.Equal("B1", (string?)line?["part"]);
        Assert.Equal(7, (int?)line?["order"]);
        Assert.Equal("The \"arm\" waits.", (string?)line?["message"]);
        Assert.Contains("Too late.", (string?)line?["error"], StringComparison.Ordinal);
    }

    private static string Write(KeyValuePair<string, object?>[] fields, Exception error)
    {
        FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        JsonLineFormatter formatter =
            new(Options.Create(new JsonLineOptions { Run = "run-7" }), time);
        using StringWriter text = new();
        LogEntry<KeyValuePair<string, object?>[]> entry = new(
            LogLevel.Warning, "Test", default, fields, error, (_, _) => "The \"arm\" waits.");
        formatter.Write(entry, null, text);
        return text.ToString();
    }
}
