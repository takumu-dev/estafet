using System.Text.Json;

namespace Acme.Device;

/// <summary>Reads the file that has all data of the run.</summary>
internal static class RunFile
{
    /// <summary>Returns the time of each program of the machine.</summary>
    public static IReadOnlyDictionary<int, TimeSpan> ReadDurations(string path, string machine)
    {
        using var run = JsonDocument.Parse(File.ReadAllText(path));
        string? type = run.RootElement.GetProperty("machines").EnumerateArray()
            .Single(entry => entry.GetProperty("name").GetString() == machine)
            .GetProperty("type").GetString();
        return run.RootElement.GetProperty("programs").EnumerateArray()
            .Where(program => program.GetProperty("machine_type").GetString() == type)
            .ToDictionary(
                program => program.GetProperty("number").GetInt32(),
                program => TimeSpan.FromSeconds(program.GetProperty("duration").GetDouble()));
    }
}
