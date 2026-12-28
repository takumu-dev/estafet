namespace Estafet.Scheduler.Plugins.WashModbus.Tests;

/// <summary>The messages in api/wash-modbus/examples/. The tests of the wash program use the same ones.
/// </summary>
internal static class Examples
{
    /// <summary>The number of the order in the examples.</summary>
    public const int Order = 70001;

    /// <summary>The number of the wash program in the examples.</summary>
    public const int Program = 4;

    /// <summary>Returns a message as bytes in the hexadecimal form.</summary>
    public static string Read(string example) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wash-modbus", $"{example}.txt"))
            .TrimEnd('\n');

    /// <summary>Returns a message with a different number, because each request has a new one.</summary>
    public static string Read(string example, int message) =>
        string.Concat(message.ToString("X4", null).Insert(2, " "), Read(example).AsSpan(5));
}
