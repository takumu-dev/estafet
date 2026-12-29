namespace Estafet.Scheduler.Plugins.Stavrack;

/// <summary>The plugin for the devices of Stavrack. The storage robot H20 has the API in
/// api/storage-soap/storage.wsdl, and the settings in <see cref="StorageRobotSettings"/>.</summary>
public sealed class StavrackPlugin : IStorageRobotPlugin
{
    /// <inheritdoc/>
    public string Name => "stavrack";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> StorageRobots { get; } =
        [new DeviceProduct("Stavrack", "H20")];

    /// <inheritdoc/>
    public Checked<IStorageRobot> ConnectStorageRobot(
        DeviceEntry device, PluginServices services) =>
        WebAddress.Read(device.Address).AndThen(address =>
            PluginSettings.ReadWithAskInterval<StorageRobotSettings>(device.Settings).AndThen<IStorageRobot>(
#pragma warning disable CA2000 // The scheduler gets the robot, and disposes it.
                settings => new Checked<IStorageRobot>.Valid(new SoapStorageRobot(
                    device.Name,
                    SoapConnection.Open(new Uri(address, "/storage")),
                    new ConnectionKeeper(services.RealTime),
                    services.Clock,
                    settings.AskInterval))));
#pragma warning restore CA2000
}
