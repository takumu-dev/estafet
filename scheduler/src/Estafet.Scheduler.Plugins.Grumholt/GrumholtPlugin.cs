using Estafet.Scheduler.TcpConnections;

namespace Estafet.Scheduler.Plugins.Grumholt;

/// <summary>The plugin for the devices of Grumholt. The arm 300 has the text commands in
/// api/arm-text/README.md, and the settings in <see cref="ArmSettings"/>.</summary>
public sealed class GrumholtPlugin : IArmPlugin
{
    /// <inheritdoc/>
    public string Name => "grumholt";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> Arms { get; } =
        [new DeviceProduct("Grumholt", "300")];

    /// <inheritdoc/>
    public Checked<IArm> ConnectArm(DeviceEntry device, PluginServices services) =>
        HostAddress.Read(device.Address, "tcp").AndThen(address =>
            PluginSettings.ReadWithAskInterval<ArmSettings>(device.Settings).AndThen<IArm>(
#pragma warning disable CA2000 // The scheduler gets the arm, and disposes it.
                settings => new Checked<IArm>.Valid(new TextArm(
                    device.Name,
                    new LineConnection(new TcpConnection(
                        address.IdnHost, address.Port, services.RealTime)),
                    new ConnectionKeeper(services.RealTime),
                    services.Clock,
                    settings.AskInterval))));
#pragma warning restore CA2000
}
