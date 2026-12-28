using Estafet.Scheduler.TcpConnections;

namespace Estafet.Scheduler.Plugins.ArmText;

/// <summary>
/// The plugin for arms with the text commands in api/arm-text/README.md.
/// <see cref="ArmTextSettings"/> has its settings.
/// </summary>
public sealed class ArmTextPlugin : IArmPlugin
{
    /// <inheritdoc/>
    public string Name => "arm-text";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> Products { get; } =
        [new DeviceProduct("Grumholt", "300")];

    /// <inheritdoc/>
    public Checked<IArm> Connect(DeviceEntry device, PluginServices services) =>
        HostAddress.Read(device.Address, "tcp").AndThen(address =>
            PluginSettings.Read<ArmTextSettings>(device.Settings).AndThen<IArm>(
                settings => settings.AskInterval > TimeSpan.Zero
#pragma warning disable CA2000 // The scheduler gets the arm, and disposes it.
                    ? new Checked<IArm>.Valid(new TextArm(
                        device.Name,
                        new LineConnection(new TcpConnection(
                            address.IdnHost, address.Port, services.RealTime)),
                        new ConnectionKeeper(services.RealTime),
                        services.Clock,
                        settings.AskInterval))
#pragma warning restore CA2000
                    : new Checked<IArm>.NotValid("The setting ask_interval is not above 0.")));
}
