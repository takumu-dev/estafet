using Estafet.Scheduler.Plugins;
using Path = System.IO.Path;

namespace Estafet.Scheduler.Devices.Installed;

/// <summary>The folder with the plugins that are not built together with the scheduler. Each plugin
/// has its own folder there, with the name that people write in the factory file.</summary>
/// <param name="path">The folder. It is not an error when it does not exist.</param>
internal sealed class PluginFolder(string path)
{
    /// <summary>
    /// Loads only the plugins that a run needs, because the code of a plugin starts when the
    /// scheduler loads it.
    /// </summary>
    /// <param name="names">The names of the plugins in the run file.</param>
    /// <param name="builtIn">The plugins that are built together with the scheduler.</param>
    /// <returns>The plugins from the folder, or one sentence for each problem.</returns>
    public Checked<IReadOnlyList<IDevicePlugin>> Load(
        IEnumerable<string> names, IReadOnlyList<IDevicePlugin> builtIn)
    {
        IReadOnlyList<string> folders;
        try
        {
            folders = Folders(names);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new Checked<IReadOnlyList<IDevicePlugin>>.NotValid(
                $"The scheduler cannot read the plugin folder: {error.Message}");
        }

        List<IDevicePlugin> plugins = [];
        List<string> problems = [];
        foreach (string folder in folders)
        {
            switch (LoadPlugin(folder, builtIn))
            {
                case Checked<IDevicePlugin>.Valid(IDevicePlugin plugin):
                    plugins.Add(plugin);
                    break;
                case Checked<IDevicePlugin>.NotValid(string reason):
                    problems.Add(reason);
                    break;
                default:
                    throw new InvalidOperationException("The result of the plugin is unknown.");
            }
        }

        return problems.Count == 0
            ? new Checked<IReadOnlyList<IDevicePlugin>>.Valid(plugins)
            : new Checked<IReadOnlyList<IDevicePlugin>>.NotValid(string.Join(' ', problems));
    }

    /// <summary>A name comes from a file, so it is never a part of a path here.</summary>
    private IReadOnlyList<string> Folders(IEnumerable<string> names) =>
        Directory.Exists(path)
            ?
            [
                .. Directory.EnumerateDirectories(path)
                    .IntersectBy(names, Path.GetFileName, StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal),
            ]
            : [];

    private static Checked<IDevicePlugin> LoadPlugin(
        string folder, IReadOnlyList<IDevicePlugin> builtIn)
    {
        string name = Path.GetFileName(folder);
        return builtIn.Any(plugin => plugin.Name == name)
            ? new Checked<IDevicePlugin>.NotValid(
                $"There are two plugins with the name {name}: one is a part of the scheduler, and "
                + "one is in the plugin folder.")
            : new PluginPackage(folder).Load();
    }
}
