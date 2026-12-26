using System.Text.Json;
using System.Text.Json.Serialization;

namespace Estafet.Scheduler.Plugins;

/// <summary>Reads and writes a time as a number of seconds, as in all files of Estafet.</summary>
public sealed class SecondsConverter : JsonConverter<TimeSpan>
{
    /// <inheritdoc/>
    public override TimeSpan Read(
        ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        double seconds = reader.GetDouble();
        // The library adds the position in the file to this exception.
        return Math.Abs(seconds) < TimeSpan.MaxValue.TotalSeconds
            ? TimeSpan.FromSeconds(seconds)
            : throw new JsonException();
    }

    /// <inheritdoc/>
    public override void Write(
        Utf8JsonWriter writer, TimeSpan value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value.TotalSeconds);
}
