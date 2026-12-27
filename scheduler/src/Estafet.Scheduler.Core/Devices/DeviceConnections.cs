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
        Dictionary<string, IArm> arms = ConnectAll<IArmPlugin, IArm>(
            run.Arms, "an arm", (plugin, entry) => plugin.Connect(entry, services), problems);
        Dictionary<string, IMachine> machines = ConnectAll<IMachinePlugin, IMachine>(
            run.Machines, "a machine", (plugin, entry) => plugin.Connect(entry, services), problems);
        Dictionary<string, IStorageRobot> storageRobots =
            ConnectAll<IStorageRobotPlugin, IStorageRobot>(
                run.StorageRobots,
                "a storage robot",
                (plugin, entry) => plugin.Connect(entry, services),
                problems);
        Dictionary<string, IFleetManager> fleetManagers =
            ConnectAll<IFleetManagerPlugin, IFleetManager>(
                run.Fleet is null ? [] : [run.Fleet.Manager],
                "a fleet manager",
                (plugin, entry) => plugin.Connect(entry, services),
                problems);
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
        IEnumerable<Device> devices,
        string kind,
        Func<TPlugin, DeviceEntry, Checked<TDevice>> connect,
        List<string> problems)
        where TPlugin : IDevicePlugin
        where TDevice : IDevice
    {
        Dictionary<string, TDevice> connected = [];
        foreach (Device device in devices)
        {
            switch (Connect(device, kind, connect))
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
        Device device, string kind, Func<TPlugin, DeviceEntry, Checked<TDevice>> connect)
        where TPlugin : IDevicePlugin
        where TDevice : IDevice
    {
        TPlugin[] candidates = [.. plugins.OfType<TPlugin>()];
        if (candidates.SingleOrDefault(plugin => plugin.Name == device.Plugin)
            is not TPlugin plugin)
        {
            string names = string.Join(", ", candidates.Select(plugin => plugin.Name));
            return new Checked<TDevice>.NotValid(
                $"There is no plugin {device.Plugin} for {kind}, only {names}.");
        }

        DeviceProduct product = new(device.Vendor, device.Model);
        if (!plugin.Products.Contains(product))
        {
            string supported = string.Join(
                ", ", plugin.Products.Select(product => $"{product.Vendor} {product.Model}"));
            return new Checked<TDevice>.NotValid(
                $"The plugin {plugin.Name} does not support the product {product.Vendor} "
                + $"{product.Model}, only {supported}.");
        }

        return connect(
            plugin, new DeviceEntry(device.Name, product, device.Address, device.Settings));
    }
}
