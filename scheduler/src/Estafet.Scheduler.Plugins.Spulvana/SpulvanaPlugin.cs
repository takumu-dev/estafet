using Estafet.Scheduler.TcpConnections;

namespace Estafet.Scheduler.Plugins.Spulvana;

/// <summary>The plugin for the devices of Spulvana. The wash machine W2 has the registers in
/// api/wash-modbus/README.md, and the settings in <see cref="WashSettings"/>.</summary>
public sealed class SpulvanaPlugin : IMachinePlugin
{
    /// <inheritdoc/>
    public string Name => "spulvana";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> Machines { get; } = [new DeviceProduct("Spulvana", "W2")];

    /// <inheritdoc/>
    public Checked<IMachine> ConnectMachine(DeviceEntry device, PluginServices services) =>
        HostAddress.Read(device.Address, "tcp").AndThen(address =>
            PluginSettings.ReadWithAskInterval<WashSettings>(device.Settings).AndThen<IMachine>(
#pragma warning disable CA2000 // The scheduler gets the machine, and disposes it.
                settings => new Checked<IMachine>.Valid(new ModbusWash(
                    device.Name,
                    new ModbusConnection(new TcpConnection(
                        address.IdnHost, address.Port, services.RealTime)),
                    new ConnectionKeeper(services.RealTime),
                    services.Clock,
                    settings.AskInterval))));
#pragma warning restore CA2000
}
