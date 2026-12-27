using System.Text.Json;
using System.Text.Json.Serialization;

namespace Estafet.Scheduler.Plugins;

/// <summary>The form of the JSON in all files and device APIs of Estafet.</summary>
public static class JsonForm
{
    /// <summary>
    /// The names are in snake_case, and a time is a number of seconds. An absent or empty value is an
    /// error if the type does not permit it. Nobody can change these options: a user that needs
    /// more makes a copy.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = Make();

    private static JsonSerializerOptions Make()
    {
        JsonSerializerOptions options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            Converters =
            {
                new JsonStringEnumConverter(
                    JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false),
                new SecondsConverter(),
            },
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
