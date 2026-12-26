using System.Text.Json;
using System.Text.Json.Serialization;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Runs;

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

    public static Checked<RunFile> Read(string path)
    {
        try
        {
            using FileStream file = File.OpenRead(path);
            RunFile? run = JsonSerializer.Deserialize<RunFile>(file, _options);
            return run is null
                ? new Checked<RunFile>.NotValid("The run file is empty.")
                : new Checked<RunFile>.Valid(run);
        }
        catch (Exception error)
            when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Checked<RunFile>.NotValid(error.Message);
        }
    }
}
