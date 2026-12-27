namespace Estafet.Scheduler.Plugins.StorageSoap;

/// <summary>
/// The plugin for storage robots with the API in api/storage-soap/storage.wsdl.
/// <see cref="StorageSoapSettings"/> has its settings.
/// </summary>
public sealed class StorageSoapPlugin : IStorageRobotPlugin
{
    /// <inheritdoc/>
    public string Name => "storage-soap";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> Products { get; } =
        [new DeviceProduct("Stavrack", "H20")];

    /// <inheritdoc/>
    public Checked<IStorageRobot> Connect(DeviceEntry device, PluginServices services) =>
        WebAddress.Read(device.Address).AndThen(address =>
            PluginSettings.Read<StorageSoapSettings>(device.Settings).AndThen<IStorageRobot>(
                settings => settings.AskInterval > TimeSpan.Zero
#pragma warning disable CA2000 // The scheduler gets the robot, and disposes it.
                    ? new Checked<IStorageRobot>.Valid(new SoapStorageRobot(
                        device.Name,
                        SoapConnection.Open(new Uri(address, "/storage")),
                        new ConnectionKeeper(services.RealTime),
                        services.Clock,
                        settings.AskInterval))
#pragma warning restore CA2000
                    : new Checked<IStorageRobot>.NotValid(
                        "The setting ask_interval is not above 0.")));
}
