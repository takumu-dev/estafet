namespace Estafet.Scheduler.Plugins.ArmGrpc;

/// <summary>The plugin for arms with the API in api/arm-grpc/arm.proto. It has no settings.</summary>
public sealed class ArmGrpcPlugin : IArmPlugin
{
    /// <inheritdoc/>
    public string Name => "arm-grpc";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> Products { get; } =
        [new DeviceProduct("Ostrimek", "T6")];

    /// <inheritdoc/>
    public Checked<IArm> Connect(DeviceEntry device, PluginServices services) =>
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
