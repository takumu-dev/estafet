using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.RestConnections;

namespace Acme.Estafet;

/// <summary>The plugin for the devices of Acme. The scheduler finds this class, because it is the
/// only public one that implements a plugin interface.</summary>
public sealed class AcmePlugin : IMachinePlugin
{
    /// <summary>The name in the factory file. The folder of the plugin has the same name.</summary>
    public string Name => "acme";

    /// <summary>The machines that you tested with this plugin.</summary>
    public IReadOnlyList<DeviceProduct> Machines { get; } = [new DeviceProduct("Acme", "Eye 1")];

    /// <inheritdoc/>
    public Checked<IMachine> ConnectMachine(DeviceEntry device, PluginServices services) =>
        WebAddress.Read(device.Address).AndThen(address =>
            PluginSettings.ReadWithAskInterval<InspectionSettings>(device.Settings).AndThen<IMachine>(
                settings => new Checked<IMachine>.Valid(new InspectionMachine(
                    device.Name,
                    RestConnection.Open(address, services.RealTime),
                    new ConnectionKeeper(services.RealTime),
                    services.Clock,
                    settings.AskInterval))));
}
