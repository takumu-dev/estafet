namespace Estafet.Scheduler.Plugins.Grumholt.Tests;

/// <summary>The lines in api/arm-text/examples/. The tests of the arm program use the same ones.
/// </summary>
internal static class Examples
{
    public static string Read(string example) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "arm-text", $"{example}.txt"))
            .TrimEnd('\n');
}
