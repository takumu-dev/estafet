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
    public Checked<IArm> Connect(DeviceEntry device, PluginServices services)
    {
        switch (WebAddress.Read(device.Address), PluginSettings.Read<NoSettings>(device.Settings))
        {
            case (Checked<Uri>.NotValid(string reason), _):
                return new Checked<IArm>.NotValid(reason);
            case (_, Checked<NoSettings>.NotValid(string reason)):
                return new Checked<IArm>.NotValid(reason);
            case (Checked<Uri>.Valid(Uri address), _):
#pragma warning disable CA2000 // The scheduler gets the arm, and disposes it.
                return new Checked<IArm>.Valid(new GrpcArm(
                    device.Name, address, new ConnectionKeeper(services.RealTime)));
#pragma warning restore CA2000
            default:
                throw new InvalidOperationException("The result of the check is unknown.");
        }
    }

    private sealed record NoSettings;
}
