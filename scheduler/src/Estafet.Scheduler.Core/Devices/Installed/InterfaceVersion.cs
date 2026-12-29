using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Estafet.Scheduler.Plugins;
using Path = System.IO.Path;

namespace Estafet.Scheduler.Devices.Installed;

/// <summary>Compares the version of the plugin interface with the one that a plugin was built for.
/// The compiler writes this version into each assembly that uses the interface.</summary>
internal static class InterfaceVersion
{
    private static readonly string _name =
        typeof(IDevicePlugin).Assembly.GetName().Name ?? "";

    private static readonly Version _current =
        typeof(IDevicePlugin).Assembly.GetName().Version ?? new Version(0, 0);

    /// <summary>Checks the plugin and its libraries, and does not start their code.</summary>
    /// <returns>Why the scheduler cannot use the files in this folder, or null.</returns>
    public static string? FindProblem(string folder) =>
        Directory.EnumerateFiles(folder, "*.dll")
            .Order(StringComparer.Ordinal)
            .Select(FindProblemOfFile)
            .FirstOrDefault(problem => problem is not null);

    /// <summary>See docs/versioning.md. Before 1.0, the second number changes with each change of
    /// the interface. From 1.0, a plugin can be older than the scheduler, but not newer.</summary>
    internal static bool Permits(Version current, Version plugin) =>
        plugin.Major == current.Major
        && (current.Major == 0 ? plugin.Minor == current.Minor : plugin.Minor <= current.Minor);

    private static string? FindProblemOfFile(string file) =>
        Read(file) is Version version && !Permits(_current, version)
            ? $"{Path.GetFileName(file)} was built for the version {version.ToString(2)} "
                + $"of the plugin interface, and this scheduler has the version "
                + $"{_current.ToString(2)}."
            : null;

    /// <summary>Returns the version that this file needs, or null if it does not use the interface.
    /// </summary>
    private static Version? Read(string file)
    {
        using PEReader reader = new(File.OpenRead(file));
        try
        {
            if (!reader.HasMetadata)
            {
                return null;
            }

            MetadataReader metadata = reader.GetMetadataReader();
            return metadata.AssemblyReferences
                .Select(metadata.GetAssemblyReference)
                .Where(reference => metadata.GetString(reference.Name) == _name)
                .Select(reference => reference.Version)
                .FirstOrDefault();
        }
        catch (BadImageFormatException)
        {
            // This is no .NET library. If the plugin needs it as one, the start of the plugin
            // fails.
            return null;
        }
    }
}
