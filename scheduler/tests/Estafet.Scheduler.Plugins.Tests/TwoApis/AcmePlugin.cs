using Estafet.Scheduler.RestConnections;
using Estafet.Scheduler.TcpConnections;

namespace Estafet.Scheduler.Plugins.Tests.TwoApis;

/// <summary>The plugin of an invented vendor. Its machine "Eye 1" has text commands over TCP, and the
/// newer "Eye 2" has a REST API.</summary>
public sealed class AcmePlugin : IMachinePlugin
{
    internal static DeviceProduct TextMachine { get; } = new("Acme", "Eye 1");

    internal static DeviceProduct RestMachine { get; } = new("Acme", "Eye 2");

    public string Name => "acme";

    public IReadOnlyList<DeviceProduct> Machines { get; } = [TextMachine, RestMachine];

    public Checked<IMachine> ConnectMachine(DeviceEntry device, PluginServices services) =>
        PluginSettings.Read<NoSettings>(device.Settings)
            .AndThen(_ => SelectApi(device, services.RealTime))
#pragma warning disable CA2000 // The scheduler gets the machine, and disposes it.
            .AndThen<IMachine>(api => new Checked<IMachine>.Valid(new Machine(
                device.Name, api, new ConnectionKeeper(services.RealTime), services.Clock)));
#pragma warning restore CA2000

    private static Checked<IMachineApi> SelectApi(DeviceEntry device, TimeProvider realTime) =>
        device.Product == TextMachine
            ? HostAddress.Read(device.Address, "tcp").AndThen<IMachineApi>(address =>
                new Checked<IMachineApi>.Valid(new TextApi(
                    new TcpConnection(address.IdnHost, address.Port, realTime))))
            : WebAddress.Read(device.Address).AndThen<IMachineApi>(address =>
                new Checked<IMachineApi>.Valid(new RestApi(
                    RestConnection.Open(address, realTime))));
}
