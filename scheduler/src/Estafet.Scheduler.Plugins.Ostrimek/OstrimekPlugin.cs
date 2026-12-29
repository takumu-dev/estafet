namespace Estafet.Scheduler.Plugins.Ostrimek;

/// <summary>The plugin for the devices of Ostrimek. The arm T6 has the API in
/// api/arm-grpc/arm.proto, and no settings.</summary>
public sealed class OstrimekPlugin : IArmPlugin
{
    /// <inheritdoc/>
    public string Name => "ostrimek";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> Arms { get; } =
        [new DeviceProduct("Ostrimek", "T6")];

    /// <inheritdoc/>
    public Checked<IArm> ConnectArm(DeviceEntry device, PluginServices services) =>
        WebAddress.Read(device.Address).AndThen(address =>
            PluginSettings.Read<NoSettings>(device.Settings).AndThen<IArm>(_ =>
#pragma warning disable CA2000 // The scheduler gets the arm, and disposes it.
                new Checked<IArm>.Valid(new GrpcArm(
                    device.Name,
                    address,
                    new ConnectionKeeper(services.RealTime),
                    services.Clock))));
#pragma warning restore CA2000
}
