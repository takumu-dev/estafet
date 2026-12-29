using System.Text.Json;

namespace Estafet.Scheduler.Plugins;

/// <summary>
/// The support for the devices of one vendor, also if they have different APIs. A plugin is a
/// public class with a constructor that has no parameters. It implements one or more of
/// <see cref="IArmPlugin"/>, <see cref="IMachinePlugin"/>, <see cref="IStorageRobotPlugin"/> and
/// <see cref="IFleetManagerPlugin"/>. If many vendors follow the same full standard, one plugin can
/// support this standard for all of them.
/// </summary>
public interface IDevicePlugin
{
    /// <summary>
    /// The name that people write in the factory file. It has only small letters, digits and hyphens.
    /// It is the name of the vendor, for example "acme-robotics" for Acme Robotics, or the name of
    /// the standard that the plugin supports.
    /// </summary>
    string Name { get; }
}

/// <summary>The support for arms.</summary>
public interface IArmPlugin : IDevicePlugin
{
    /// <summary>
    /// The arms that people tested with this plugin. The scheduler does not start with a different
    /// one, because it can have a different API.
    /// </summary>
    IReadOnlyList<DeviceProduct> Arms { get; }

    /// <summary>
    /// Checks the address and the settings of an arm, and makes the connection object for it. This
    /// function does not wait for the arm: <see cref="IDevice.WaitUntilReadyAsync"/> does this.
    /// </summary>
    /// <param name="device">The data of the arm in the factory file. Its product is one of
    /// <see cref="Arms"/>. If two of them have different APIs, the product selects the API.</param>
    /// <param name="services">What the scheduler gives to each plugin.</param>
    /// <returns>The arm, or one sentence that says what is wrong in the factory file.</returns>
    Checked<IArm> ConnectArm(DeviceEntry device, PluginServices services);
}

/// <summary>The support for machines.</summary>
public interface IMachinePlugin : IDevicePlugin
{
    /// <summary>
    /// The machines that people tested with this plugin. The scheduler does not start with a
    /// different one, because it can have a different API.
    /// </summary>
    IReadOnlyList<DeviceProduct> Machines { get; }

    /// <summary>
    /// Checks the address and the settings of a machine, and makes the connection object for it. This
    /// function does not wait for the machine: <see cref="IDevice.WaitUntilReadyAsync"/> does this.
    /// </summary>
    /// <param name="device">The data of the machine in the factory file. Its product is one of
    /// <see cref="Machines"/>. If two of them have different APIs, the product selects the
    /// API.</param>
    /// <param name="services">What the scheduler gives to each plugin.</param>
    /// <returns>The machine, or one sentence that says what is wrong in the factory file.</returns>
    Checked<IMachine> ConnectMachine(DeviceEntry device, PluginServices services);
}

/// <summary>The support for storage robots.</summary>
public interface IStorageRobotPlugin : IDevicePlugin
{
    /// <summary>
    /// The storage robots that people tested with this plugin. The scheduler does not start with a
    /// different one, because it can have a different API.
    /// </summary>
    IReadOnlyList<DeviceProduct> StorageRobots { get; }

    /// <summary>
    /// Checks the address and the settings of a storage robot, and makes the connection object for
    /// it. This function does not wait for the storage robot:
    /// <see cref="IDevice.WaitUntilReadyAsync"/> does this.
    /// </summary>
    /// <param name="device">The data of the storage robot in the factory file. Its product is one
    /// of <see cref="StorageRobots"/>. If two of them have different APIs, the product selects the
    /// API.</param>
    /// <param name="services">What the scheduler gives to each plugin.</param>
    /// <returns>The storage robot, or one sentence that says what is wrong in the factory
    /// file.</returns>
    Checked<IStorageRobot> ConnectStorageRobot(DeviceEntry device, PluginServices services);
}

/// <summary>The support for fleet managers.</summary>
public interface IFleetManagerPlugin : IDevicePlugin
{
    /// <summary>
    /// The fleet managers that people tested with this plugin. The scheduler does not start with a
    /// different one, because it can have a different API.
    /// </summary>
    IReadOnlyList<DeviceProduct> FleetManagers { get; }

    /// <summary>
    /// Checks the address and the settings of a fleet manager, and makes the connection object for
    /// it. This function does not wait for the fleet manager:
    /// <see cref="IDevice.WaitUntilReadyAsync"/> does this.
    /// </summary>
    /// <param name="device">The data of the fleet manager in the factory file. Its product is one
    /// of <see cref="FleetManagers"/>. If two of them have different APIs, the product selects the
    /// API.</param>
    /// <param name="services">What the scheduler gives to each plugin.</param>
    /// <returns>The fleet manager, or one sentence that says what is wrong in the factory
    /// file.</returns>
    Checked<IFleetManager> ConnectFleetManager(DeviceEntry device, PluginServices services);
}

/// <summary>A device type that somebody sells.</summary>
/// <param name="Vendor">The company that makes the device.</param>
/// <param name="Model">The name that the vendor gives to this type.</param>
public sealed record DeviceProduct(string Vendor, string Model);

/// <summary>What the factory file says about one device.</summary>
/// <param name="Name">The name of the device. It is unique in the factory.</param>
/// <param name="Product">One of the products that the plugin has for this kind of device.</param>
/// <param name="Address">Where the device is. Each device API has its own form of address, so only
/// the plugin knows if the text is correct.</param>
/// <param name="Settings">A JSON object with the settings of the plugin. It is empty when the factory
/// file has no settings. <see cref="PluginSettings.Read"/> makes a type from it.</param>
public sealed record DeviceEntry(
    string Name, DeviceProduct Product, string Address, JsonElement Settings);

/// <summary>What the scheduler gives to each plugin.</summary>
/// <param name="Clock">The clock of the run. All times in a report are times of this clock.</param>
/// <param name="RealTime">The time of the computer, only for the limits of a connection.</param>
public sealed record PluginServices(IRunClock Clock, TimeProvider RealTime);
