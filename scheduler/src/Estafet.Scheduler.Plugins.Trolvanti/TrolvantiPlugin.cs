using Estafet.Scheduler.RestConnections;

namespace Estafet.Scheduler.Plugins.Trolvanti;

/// <summary>The plugin for the devices of Trolvanti. The fleet manager Fleet has the API in
/// api/fleet/openapi.yaml, and no settings.</summary>
public sealed class TrolvantiPlugin : IFleetManagerPlugin
{
    /// <inheritdoc/>
    public string Name => "trolvanti";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> FleetManagers { get; } =
        [new DeviceProduct("Trolvanti", "Fleet")];

    /// <inheritdoc/>
    public Checked<IFleetManager> ConnectFleetManager(
        DeviceEntry device, PluginServices services) =>
        WebAddress.Read(device.Address).AndThen(address =>
            PluginSettings.Read<NoSettings>(device.Settings).AndThen<IFleetManager>(_ =>
#pragma warning disable CA2000 // The scheduler gets the fleet manager, and disposes it.
                new Checked<IFleetManager>.Valid(new RestFleetManager(
                    device.Name,
                    RestConnection.Open(address, services.RealTime),
                    new ConnectionKeeper(services.RealTime),
                    services.Clock))));
#pragma warning restore CA2000
}
