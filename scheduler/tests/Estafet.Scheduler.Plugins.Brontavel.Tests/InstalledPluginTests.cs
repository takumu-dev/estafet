using Estafet.Scheduler.Devices.Installed;
using Estafet.Scheduler.Plugins.Testing;

namespace Estafet.Scheduler.Plugins.Brontavel.Tests;

/// <summary>The same rules for the published plugin in a plugin folder. The libraries of ROS 2 are
/// in machine code, and they are on the computer and not in the folder.</summary>
public sealed class InstalledPluginTests : ArmPluginRules<InstalledBrontavelPlugin>
{
    protected override Task<TestDevice> StartDeviceAsync()
    {
        Ros.SkipTestWithoutRos();
        return Task.FromResult<TestDevice>(new TestArm());
    }
}

/// <summary>Gives all calls to the plugin that the scheduler loaded from the folder.</summary>
public sealed class InstalledBrontavelPlugin : IArmPlugin
{
    private static readonly Lazy<IArmPlugin> _plugin = new(Load);

    private static IArmPlugin Installed => _plugin.Value;

    public string Name => Installed.Name;

    public IReadOnlyList<DeviceProduct> Arms => Installed.Arms;

    public Checked<IArm> ConnectArm(DeviceEntry device, PluginServices services) =>
        Installed.ConnectArm(device, services);

    private static IArmPlugin Load()
    {
        PluginFolder folder = new(Path.Combine(AppContext.BaseDirectory, "plugins"));
        IDevicePlugin plugin = folder.Load(["brontavel"], []) switch
        {
            Checked<IReadOnlyList<IDevicePlugin>>.Valid(var plugins) => Assert.Single(plugins),
            Checked<IReadOnlyList<IDevicePlugin>>.NotValid(string reason) =>
                throw new InvalidOperationException(reason),
            _ => throw new InvalidOperationException("The result of the plugin is unknown."),
        };
        // This project also refers to the plugin, and this must not be the same copy.
        Assert.NotEqual(typeof(BrontavelPlugin), plugin.GetType());
        return Assert.IsType<IArmPlugin>(plugin, exactMatch: false);
    }
}
