using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Devices;

/// <summary>How the scheduler uses the plugins for one kind of device.</summary>
/// <typeparam name="TPlugin">The interface of the plugins for this kind.</typeparam>
/// <typeparam name="TDevice">What such a plugin connects to.</typeparam>
/// <param name="Name">The kind with its article, for the error messages.</param>
/// <param name="Products">Returns the products of a plugin for this kind. A plugin can support more
/// than one kind, and each kind has its own list.</param>
/// <param name="Connect">Connects a plugin to a device of this kind.</param>
internal sealed record DeviceKind<TPlugin, TDevice>(
    string Name,
    Func<TPlugin, IReadOnlyList<DeviceProduct>> Products,
    Func<TPlugin, DeviceEntry, PluginServices, Checked<TDevice>> Connect)
    where TPlugin : IDevicePlugin
    where TDevice : IDevice;

/// <summary>All kinds of devices that the scheduler knows.</summary>
internal static class DeviceKinds
{
    public static DeviceKind<IArmPlugin, IArm> Arm { get; } = new(
        "an arm",
        plugin => plugin.Arms,
        (plugin, device, services) => plugin.ConnectArm(device, services));

    public static DeviceKind<IMachinePlugin, IMachine> Machine { get; } = new(
        "a machine",
        plugin => plugin.Machines,
        (plugin, device, services) => plugin.ConnectMachine(device, services));

    public static DeviceKind<IStorageRobotPlugin, IStorageRobot> StorageRobot { get; } = new(
        "a storage robot",
        plugin => plugin.StorageRobots,
        (plugin, device, services) => plugin.ConnectStorageRobot(device, services));

    public static DeviceKind<IFleetManagerPlugin, IFleetManager> FleetManager { get; } = new(
        "a fleet manager",
        plugin => plugin.FleetManagers,
        (plugin, device, services) => plugin.ConnectFleetManager(device, services));
}
