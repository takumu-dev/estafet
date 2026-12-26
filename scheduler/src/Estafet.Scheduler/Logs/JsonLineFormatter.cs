using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace Estafet.Scheduler.Logs;

/// <summary>The name of the run, for each log line.</summary>
internal sealed class JsonLineOptions : ConsoleFormatterOptions
{
    public string Run { get; set; } = "";
}

/// <summary>Writes one JSON object for each record, with the same fields as the other programs.
/// </summary>
internal sealed class JsonLineFormatter(IOptions<JsonLineOptions> options, TimeProvider realTime)
    : ConsoleFormatter(FormatterName)
{
    public const string FormatterName = "estafet";

    public override void Write<TState>(
        in LogEntry<TState> logEntry,
        IExternalScopeProvider? scopeProvider,
        TextWriter textWriter)
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter json = new(buffer))
        {
            json.WriteStartObject();
            json.WriteString(
                "time", realTime.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", null));
            json.WriteString("level", LevelName(logEntry.LogLevel));
            json.WriteString("program", "scheduler");
            json.WriteString("run", options.Value.Run);
            WriteFields(json, logEntry.State);
            json.WriteString("message", logEntry.Formatter(logEntry.State, logEntry.Exception));
            if (logEntry.Exception is not null)
            {
                json.WriteString("error", logEntry.Exception.ToString());
            }

            json.WriteEndObject();
        }

        textWriter.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
    }

    /// <summary>People search for a part or an order, so these are also separate fields.</summary>
    private static void WriteFields<TState>(Utf8JsonWriter json, TState state)
    {
        if (state is not IReadOnlyList<KeyValuePair<string, object?>> values)
        {
            return;
        }

        foreach ((string name, object? value) in values)
        {
            switch (name, value)
            {
                case ("Part", string part):
                    json.WriteString("part", part);
                    break;
                case ("Order", int order):
                    json.WriteNumber("order", order);
                    break;
                default:
                    break;
            }
        }
    }

    private static string LevelName(LogLevel level) => level switch
    {
        LogLevel.Information => "info",
        LogLevel.Warning => "warning",
        LogLevel.Error => "error",
        LogLevel.Critical => "critical",
        _ => "debug",
    };
}
