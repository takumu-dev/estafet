using System.Reflection;
using Estafet.Scheduler.Plugins;
using Path = System.IO.Path;

namespace Estafet.Scheduler.Devices.Installed;

/// <summary>The files of one plugin: its assembly and all libraries that it needs.</summary>
/// <param name="folder">The folder of the plugin. It has the name of the plugin.</param>
internal sealed class PluginPackage(string folder)
{
    private string Name => Path.GetFileName(folder);

    public Checked<IDevicePlugin> Load()
    {
        try
        {
            return LoadFiles();
        }
        catch (TargetInvocationException error)
        {
            return Refuse($"it does not start: {error.InnerException?.Message}");
        }
#pragma warning disable CA1031 // The code of a plugin and a damaged file can give any exception.
        catch (Exception error)
#pragma warning restore CA1031
        {
            return Refuse($"it cannot be loaded: {error.Message}");
        }
    }

    private Checked<IDevicePlugin> LoadFiles()
    {
        string[] files = Directory.GetFiles(folder, "*" + PluginFileList.End);
        if (files is not [string file])
        {
            return Refuse(
                $"its folder has {files.Length} files with the end {PluginFileList.End}, and not "
                + "one. Copy all files that \"dotnet publish\" makes for the plugin.");
        }

        PluginFileList list = new(file);
        if (list.FindMissingFile() is string missing)
        {
            return Refuse(
                $"the file {missing} is missing. Copy all files that \"dotnet publish\" makes for "
                + "the plugin.");
        }

        // Before the scheduler loads the plugin. A plugin for a different version can have methods
        // that are missing, and then its error is not clear.
        return InterfaceVersion.FindProblem(folder) is string problem
            ? Refuse(problem)
            : LoadAssembly(list.Assembly);
    }

    private Checked<IDevicePlugin> LoadAssembly(string path)
    {
        PluginLoadContext context = new(path);
        Assembly assembly = context.LoadFromAssemblyPath(path);
        // .NET loads a library only at its first use. A wrong one must not stop a later order.
        foreach (AssemblyName name in assembly.GetReferencedAssemblies())
        {
            _ = context.LoadFromAssemblyName(name);
        }

        Type[] types =
        [
            .. assembly.GetExportedTypes()
                .Where(type => type.IsAssignableTo(typeof(IDevicePlugin)) && !type.IsAbstract),
        ];
        return types is [Type type]
            ? Create(type)
            : Refuse(
                $"{Path.GetFileName(path)} has {types.Length} public classes that implement a "
                + "plugin interface, and not one.");
    }

    private Checked<IDevicePlugin> Create(Type type)
    {
        if (type.GetConstructor(Type.EmptyTypes) is not ConstructorInfo constructor)
        {
            return Refuse($"the class {type.Name} has no public constructor without parameters.");
        }

        var plugin = (IDevicePlugin)constructor.Invoke(null);
        return plugin.Name == Name
            ? new Checked<IDevicePlugin>.Valid(plugin)
            : Refuse($"it has the name {plugin.Name}, and its folder must have the same name.");
    }

    /// <summary>The start command shows only one line, and an error text of .NET can have more.
    /// </summary>
    private Checked<IDevicePlugin>.NotValid Refuse(string reason) =>
        new($"The scheduler cannot use the plugin {Name}: "
            + string.Join(' ', reason.Split(default(char[]), StringSplitOptions.RemoveEmptyEntries)));
}
