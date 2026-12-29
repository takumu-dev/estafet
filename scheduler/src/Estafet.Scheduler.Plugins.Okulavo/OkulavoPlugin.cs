using Estafet.Scheduler.RestConnections;

namespace Estafet.Scheduler.Plugins.Okulavo;

/// <summary>The plugin for the devices of Okulavo. The inspection machine S2 has the API in
/// api/inspection/openapi.yaml, and the settings in <see cref="InspectionSettings"/>.</summary>
public sealed class OkulavoPlugin : IMachinePlugin
{
    /// <inheritdoc/>
    public string Name => "okulavo";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> Machines { get; } =
        [new DeviceProduct("Okulavo", "S2")];

    /// <inheritdoc/>
    public Checked<IMachine> ConnectMachine(DeviceEntry device, PluginServices services) =>
        WebAddress.Read(device.Address).AndThen(address =>
            PluginSettings.ReadWithAskInterval<InspectionSettings>(device.Settings).AndThen<IMachine>(
#pragma warning disable CA2000 // The scheduler gets the machine, and disposes it.
                settings => new Checked<IMachine>.Valid(new RestInspectionMachine(
                    device.Name,
                    RestConnection.Open(address, services.RealTime),
                    new ConnectionKeeper(services.RealTime),
                    services.Clock,
                    settings.AskInterval))));
#pragma warning restore CA2000
}
