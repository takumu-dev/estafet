using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Plugins.ArmGrpc;
using Estafet.Scheduler.Plugins.ArmRos2;
using Estafet.Scheduler.Plugins.ArmText;
using Estafet.Scheduler.Plugins.CncOpcUa;
using Estafet.Scheduler.Plugins.Fleet;
using Estafet.Scheduler.Plugins.Inspection;
using Estafet.Scheduler.Plugins.StorageSoap;
using Estafet.Scheduler.Plugins.WashModbus;

namespace Estafet.Scheduler;

/// <summary>The plugins that are built together with the scheduler. This is the only place that
/// knows them.</summary>
internal static class BuiltInPlugins
{
    public static IReadOnlyList<IDevicePlugin> All { get; } =
    [
        new ArmGrpcPlugin(),
        new ArmRos2Plugin(),
        new ArmTextPlugin(),
        new CncOpcUaPlugin(),
        new FleetPlugin(),
        new InspectionPlugin(),
        new StorageSoapPlugin(),
        new WashModbusPlugin(),
    ];
}
