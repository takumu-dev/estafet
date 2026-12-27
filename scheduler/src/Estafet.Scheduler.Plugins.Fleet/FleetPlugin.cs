using Estafet.Scheduler.RestConnections;

namespace Estafet.Scheduler.Plugins.Fleet;

/// <summary>The plugin for fleet managers with the API in api/fleet/openapi.yaml. It has no settings.
/// </summary>
public sealed class FleetPlugin : IFleetManagerPlugin
{
    /// <inheritdoc/>
    public string Name => "fleet";

    /// <inheritdoc/>
    public IReadOnlyList<DeviceProduct> Products { get; } =
        [new DeviceProduct("Trolvanti", "Fleet")];

    /// <inheritdoc/>
    public Checked<IFleetManager> Connect(DeviceEntry device, PluginServices services) =>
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
