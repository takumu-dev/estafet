using System.Text.Json;

namespace Estafet.Scheduler.Plugins;

/// <summary>
/// The support for one device API. A plugin is a public class with a constructor that has no
/// parameters. It implements <see cref="IArmPlugin"/>, <see cref="IMachinePlugin"/>,
/// <see cref="IStorageRobotPlugin"/> or <see cref="IFleetManagerPlugin"/>.
/// </summary>
public interface IDevicePlugin
{
    /// <summary>The name that people write in the factory file, for example "arm-grpc".</summary>
    string Name { get; }

    /// <summary>
    /// The products that people tested with this plugin. The scheduler does not start with a
    /// different one, because it can have a different API.
    /// </summary>
    IReadOnlyList<DeviceProduct> Products { get; }
}

/// <summary>The support for the API of an arm.</summary>
public interface IArmPlugin : IDevicePlugin
{
    /// <summary>
    /// Checks the address and the settings of an arm, and makes the connection object for it. This
    /// function does not wait for the arm: <see cref="IDevice.WaitUntilReadyAsync"/> does this.
    /// </summary>
    /// <param name="device">The data of the arm in the factory file.</param>
    /// <param name="services">What the scheduler gives to each plugin.</param>
    /// <returns>The arm, or one sentence that says what is wrong in the factory file.</returns>
    Checked<IArm> Connect(DeviceEntry device, PluginServices services);
}

/// <summary>The support for the API of a machine.</summary>
public interface IMachinePlugin : IDevicePlugin
{
    /// <summary>
    /// Checks the address and the settings of a machine, and makes the connection object for it. This
    /// function does not wait for the machine: <see cref="IDevice.WaitUntilReadyAsync"/> does this.
    /// </summary>
    /// <param name="device">The data of the machine in the factory file.</param>
    /// <param name="services">What the scheduler gives to each plugin.</param>
    /// <returns>The machine, or one sentence that says what is wrong in the factory file.</returns>
    Checked<IMachine> Connect(DeviceEntry device, PluginServices services);
}

/// <summary>The support for the API of a storage robot.</summary>
public interface IStorageRobotPlugin : IDevicePlugin
{
    /// <summary>
    /// Checks the address and the settings of a storage robot, and makes the connection object for it.
    /// This function does not wait for the robot: <see cref="IDevice.WaitUntilReadyAsync"/> does this.
    /// </summary>
    /// <param name="device">The data of the storage robot in the factory file.</param>
    /// <param name="services">What the scheduler gives to each plugin.</param>
    /// <returns>The storage robot, or one sentence that says what is wrong in the factory file.
    /// </returns>
    Checked<IStorageRobot> Connect(DeviceEntry device, PluginServices services);
}

/// <summary>The support for the API of a fleet manager.</summary>
public interface IFleetManagerPlugin : IDevicePlugin
{
    /// <summary>
    /// Checks the address and the settings of a fleet manager, and makes the connection object for it.
    /// This function does not wait for the program: <see cref="IDevice.WaitUntilReadyAsync"/> does
    /// this.
    /// </summary>
    /// <param name="device">The data of the fleet manager in the factory file.</param>
    /// <param name="services">What the scheduler gives to each plugin.</param>
    /// <returns>The fleet manager, or one sentence that says what is wrong in the factory file.
    /// </returns>
    Checked<IFleetManager> Connect(DeviceEntry device, PluginServices services);
}

/// <summary>A device type that somebody sells.</summary>
/// <param name="Vendor">The company that makes the device.</param>
/// <param name="Model">The name that the vendor gives to this type.</param>
public sealed record DeviceProduct(string Vendor, string Model);

/// <summary>What the factory file says about one device.</summary>
/// <param name="Name">The name of the device. It is unique in the factory.</param>
/// <param name="Product">One of the <see cref="IDevicePlugin.Products"/> of the plugin.</param>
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
