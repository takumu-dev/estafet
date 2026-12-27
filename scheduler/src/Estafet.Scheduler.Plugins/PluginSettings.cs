using System.Text.Json;
using System.Text.Json.Serialization;

namespace Estafet.Scheduler.Plugins;

/// <summary>Makes the settings of a plugin from the JSON object in the factory file.</summary>
public static class PluginSettings
{
    private static readonly JsonSerializerOptions _options = new(JsonForm.Options)
    {
        // A setting with an incorrect name would otherwise have no effect and no message.
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>
    /// Reads the settings. The names are in snake_case, and a time is a number of seconds. A setting
    /// that the type does not have is an error.
    /// </summary>
    /// <typeparam name="T">A record with one property for each setting.</typeparam>
    /// <param name="settings">The settings in the factory file.</param>
    public static Checked<T> Read<T>(JsonElement settings)
        where T : notnull
    {
        try
        {
            return settings.Deserialize<T>(_options) is T value
                ? new Checked<T>.Valid(value)
                : new Checked<T>.NotValid("The settings are empty.");
        }
        catch (JsonException error)
        {
            return new Checked<T>.NotValid($"The settings are not correct: {error.Message}");
        }
    }
}

/// <summary>The settings of a plugin that has none. Each setting in the factory file is an error.
/// </summary>
public sealed record NoSettings;
