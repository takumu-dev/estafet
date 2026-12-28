using Estafet.Scheduler.TcpConnections;

namespace Estafet.Scheduler.Plugins.WashModbus;

/// <summary>
/// The plugin for wash machines with the registers in api/wash-modbus/README.md.
/// <see cref="WashModbusSettings"/> has its settings.
/// </summary>
public sealed class WashModbusPlugin : IMachinePlugin
{
    /// <inheritdoc/>
    public string Name => "wash-modbus";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> Products { get; } = [new DeviceProduct("Spulvana", "W2")];

    /// <inheritdoc/>
    public Checked<IMachine> Connect(DeviceEntry device, PluginServices services) =>
        HostAddress.Read(device.Address, "tcp").AndThen(address =>
            PluginSettings.ReadWithAskInterval<WashModbusSettings>(device.Settings).AndThen<IMachine>(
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
