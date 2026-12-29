using System.Text.Json;
using Path = System.IO.Path;

namespace Estafet.Scheduler.Devices.Installed;

/// <summary>The list of all files that a plugin needs. The compiler writes one for the plugin, and
/// none for its libraries.</summary>
/// <param name="file">The path of the list.</param>
internal sealed class PluginFileList(string file)
{
    /// <summary>The end of the name of each such file.</summary>
    public const string End = ".deps.json";

    /// <summary>The path of the assembly of the plugin.</summary>
    public string Assembly => file[..^End.Length] + ".dll";

    /// <summary>Returns the first file that the folder does not have. Without this check, .NET
    /// notices it only at the first use of the file, and this can be during an order.</summary>
    public string? FindMissingFile()
    {
        string folder = Path.GetDirectoryName(file) ?? "";
        using var list = JsonDocument.Parse(File.ReadAllText(file));
        return Files(list.RootElement)
            .Prepend(Path.GetFileName(Assembly))
            .FirstOrDefault(name => !File.Exists(Path.Combine(folder, name)));
    }

    private static IEnumerable<string> Files(JsonElement list) =>
        from target in list.GetProperty("targets").EnumerateObject()
        from library in target.Value.EnumerateObject()
        from kind in library.Value.EnumerateObject()
        where kind.Name is "runtime" or "native" or "runtimeTargets"
        from entry in kind.Value.EnumerateObject()
            // "dotnet publish" keeps the folders only for the files of one operating system.
        select kind.Name == "runtimeTargets" ? entry.Name : Path.GetFileName(entry.Name);
}
