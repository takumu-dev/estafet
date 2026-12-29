using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Devices;

/// <summary>Gives each device of a run to the plugin that the factory file names for it.</summary>
internal sealed class DeviceConnections(
    IReadOnlyList<IDevicePlugin> plugins, PluginServices services)
{
    /// <summary>Returns all devices, or one sentence for each problem.</summary>
    public async Task<Checked<DeviceSet>> ConnectAsync(RunFile run)
    {
        List<string> problems = [];
        Dictionary<string, IArm> arms = ConnectAll(DeviceKinds.Arm, run.Arms, problems);
        Dictionary<string, IMachine> machines =
            ConnectAll(DeviceKinds.Machine, run.Machines, problems);
        Dictionary<string, IStorageRobot> storageRobots =
            ConnectAll(DeviceKinds.StorageRobot, run.StorageRobots, problems);
        Dictionary<string, IFleetManager> fleetManagers = ConnectAll(
            DeviceKinds.FleetManager, run.Fleet is null ? [] : [run.Fleet.Manager], problems);
#pragma warning disable CA2000 // The caller gets the devices, and closes them.
        DeviceSet devices = new(arms, machines, storageRobots, fleetManagers);
#pragma warning restore CA2000
        if (problems.Count == 0)
        {
            return new Checked<DeviceSet>.Valid(devices);
        }

        await devices.DisposeAsync();
        return new Checked<DeviceSet>.NotValid(string.Join(' ', problems));
    }

    private Dictionary<string, TDevice> ConnectAll<TPlugin, TDevice>(
        DeviceKind<TPlugin, TDevice> kind, IEnumerable<Device> devices, List<string> problems)
        where TPlugin : IDevicePlugin
        where TDevice : IDevice
    {
        Dictionary<string, TDevice> connected = [];
        foreach (Device device in devices)
        {
            switch (Connect(kind, device))
            {
                case Checked<TDevice>.Valid(TDevice value):
                    connected.Add(device.Name, value);
                    break;
                case Checked<TDevice>.NotValid(string reason):
                    problems.Add($"{device.Name}: {reason}");
                    break;
                default:
                    throw new InvalidOperationException("The result of the plugin is unknown.");
            }
        }

        return connected;
    }

    private Checked<TDevice> Connect<TPlugin, TDevice>(
        DeviceKind<TPlugin, TDevice> kind, Device device)
        where TPlugin : IDevicePlugin
        where TDevice : IDevice
    {
        TPlugin[] candidates = [.. plugins.OfType<TPlugin>()];
        if (candidates.SingleOrDefault(plugin => plugin.Name == device.Plugin)
            is not TPlugin plugin)
        {
            string names = string.Join(", ", candidates.Select(plugin => plugin.Name));
            return new Checked<TDevice>.NotValid(
                $"There is no plugin {device.Plugin} for {kind.Name}, only {names}.");
        }

        DeviceProduct product = new(device.Vendor, device.Model);
        IReadOnlyList<DeviceProduct> products = kind.Products(plugin);
        if (!products.Contains(product))
        {
            string supported = string.Join(
                ", ", products.Select(product => $"{product.Vendor} {product.Model}"));
            return new Checked<TDevice>.NotValid(
                $"The plugin {plugin.Name} does not support the product {product.Vendor} "
                + $"{product.Model} as {kind.Name}, only {supported}.");
        }

        return kind.Connect(
            plugin,
            new DeviceEntry(device.Name, product, device.Address, device.Settings),
            services);
    }
}
