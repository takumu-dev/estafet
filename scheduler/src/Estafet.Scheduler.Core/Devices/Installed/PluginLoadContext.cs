using System.Reflection;
using System.Runtime.Loader;
using Estafet.Scheduler.Plugins;
using Path = System.IO.Path;

namespace Estafet.Scheduler.Devices.Installed;

/// <summary>
/// Loads the libraries of one plugin from the folder of this plugin. Thus two plugins can use
/// different versions of the same library, and a plugin can use a different version than the
/// scheduler.
/// </summary>
/// <param name="assembly">The path of the assembly of the plugin.</param>
internal sealed class PluginLoadContext(string assembly)
    : AssemblyLoadContext(Path.GetFileNameWithoutExtension(assembly))
{
    private static readonly string? _interface = typeof(IDevicePlugin).Assembly.GetName().Name;

    private readonly AssemblyDependencyResolver _resolver = new(assembly);

    protected override Assembly? Load(AssemblyName assemblyName) =>
        // All plugins and the scheduler use the same interface, also when the folder has a copy of
        // it. With two copies, the class of the plugin does not implement the interface of the
        // scheduler.
        assemblyName.Name != _interface
        && _resolver.ResolveAssemblyToPath(assemblyName) is string path
            ? LoadFromAssemblyPath(path)
            : null;

    protected override nint LoadUnmanagedDll(string unmanagedDllName) =>
        _resolver.ResolveUnmanagedDllToPath(unmanagedDllName) is string path
            ? LoadUnmanagedDllFromPath(path)
            : 0;
}
