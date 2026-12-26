namespace Estafet.Scheduler.Plugins.CncOpcUa;

/// <summary>The plugin for CNC machines with the API in api/cnc-opcua/README.md. It has no settings.
/// </summary>
public sealed class CncOpcUaPlugin : IMachinePlugin
{
    /// <inheritdoc/>
    public string Name => "cnc-opcua";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> Products { get; } =
        [new DeviceProduct("Frasmark", "M5")];

    /// <inheritdoc/>
    public Checked<IMachine> Connect(DeviceEntry device, PluginServices services) =>
        HostAddress.Read(device.Address, "opc.tcp").AndThen(address =>
            PluginSettings.Read<NoSettings>(device.Settings).AndThen<IMachine>(_ =>
#pragma warning disable CA2000 // The scheduler gets the machine, and disposes it.
                new Checked<IMachine>.Valid(new OpcUaCnc(
                    device.Name,
                    address,
                    new ConnectionKeeper(services.RealTime),
                    services.Clock))));
#pragma warning restore CA2000
}
