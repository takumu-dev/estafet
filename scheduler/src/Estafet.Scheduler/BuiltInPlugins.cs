using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Plugins.ArmGrpc;
using Estafet.Scheduler.Plugins.CncOpcUa;
using Estafet.Scheduler.Plugins.Inspection;

namespace Estafet.Scheduler;

/// <summary>The plugins that are built together with the scheduler. This is the only place that
/// knows them.</summary>
internal static class BuiltInPlugins
{
    public static IReadOnlyList<IDevicePlugin> All { get; } =
        [new ArmGrpcPlugin(), new CncOpcUaPlugin(), new InspectionPlugin()];
}
