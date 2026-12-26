using System.Text.Json;
using System.Text.Json.Serialization;

namespace Estafet.Scheduler.Runs;

/// <summary>What a reader found in a run file.</summary>
internal abstract record RunFileResult
{
    internal sealed record Valid(RunFile Run) : RunFileResult;

    internal sealed record NotValid(string Reason) : RunFileResult;
}

/// <summary>Reads and checks run files.</summary>
internal static class RunFileReader
{
    private static readonly JsonSerializerOptions _options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false),
            new SecondsConverter(),
        },
    };

    public static RunFileResult Read(string path)
    {
        try
        {
            using FileStream file = File.OpenRead(path);
            RunFile? run = JsonSerializer.Deserialize<RunFile>(file, _options);
            return run is null
                ? new RunFileResult.NotValid("The run file is empty.")
                : new RunFileResult.Valid(run);
        }
        catch (Exception error)
            when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new RunFileResult.NotValid(error.Message);
        }
    }

    /// <summary>All times in the file are in seconds.</summary>
    private sealed class SecondsConverter : JsonConverter<TimeSpan>
    {
        public override TimeSpan Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            TimeSpan.FromSeconds(reader.GetDouble());

        public override void Write(
            Utf8JsonWriter writer, TimeSpan value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value.TotalSeconds);
    }
}
