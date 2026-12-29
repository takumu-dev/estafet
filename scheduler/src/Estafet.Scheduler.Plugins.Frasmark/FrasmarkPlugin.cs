namespace Estafet.Scheduler.Plugins.Frasmark;

/// <summary>The plugin for the devices of Frasmark. The CNC machine M5 has the API in
/// api/cnc-opcua/README.md, and no settings.</summary>
public sealed class FrasmarkPlugin : IMachinePlugin
{
    /// <inheritdoc/>
    public string Name => "frasmark";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> Machines { get; } =
        [new DeviceProduct("Frasmark", "M5")];

    /// <inheritdoc/>
    public Checked<IMachine> ConnectMachine(DeviceEntry device, PluginServices services) =>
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
