using Estafet.Scheduler.RestConnections;

namespace Estafet.Scheduler.Plugins.Inspection;

/// <summary>
/// The plugin for inspection machines with the API in api/inspection/openapi.yaml.
/// <see cref="InspectionSettings"/> has its settings.
/// </summary>
public sealed class InspectionPlugin : IMachinePlugin
{
    /// <inheritdoc/>
    public string Name => "inspection";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> Products { get; } =
        [new DeviceProduct("Okulavo", "S2")];

    /// <inheritdoc/>
    public Checked<IMachine> Connect(DeviceEntry device, PluginServices services) =>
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
