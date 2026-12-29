using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Plugins.Brontavel;
using Estafet.Scheduler.Plugins.Frasmark;
using Estafet.Scheduler.Plugins.Grumholt;
using Estafet.Scheduler.Plugins.Okulavo;
using Estafet.Scheduler.Plugins.Ostrimek;
using Estafet.Scheduler.Plugins.Spulvana;
using Estafet.Scheduler.Plugins.Stavrack;
using Estafet.Scheduler.Plugins.Trolvanti;

namespace Estafet.Scheduler;

/// <summary>The plugins that are built together with the scheduler. This is the only place that
/// knows them.</summary>
internal static class BuiltInPlugins
{
    public static IReadOnlyList<IDevicePlugin> All { get; } =
    [
        new BrontavelPlugin(),
        new FrasmarkPlugin(),
        new GrumholtPlugin(),
        new OkulavoPlugin(),
        new OstrimekPlugin(),
        new SpulvanaPlugin(),
        new StavrackPlugin(),
        new TrolvantiPlugin(),
    ];
}
