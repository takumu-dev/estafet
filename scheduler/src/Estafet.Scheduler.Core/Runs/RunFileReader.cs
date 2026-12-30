using System.Text.Json;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Runs;

/// <summary>Reads and checks run files.</summary>
internal static class RunFileReader
{
    public static Checked<RunFile> Read(string path)
    {
        try
        {
            using FileStream file = File.OpenRead(path);
            RunFile? run = JsonSerializer.Deserialize<RunFile>(file, JsonForm.Options);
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
