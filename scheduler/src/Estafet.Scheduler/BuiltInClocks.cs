using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Clocks.Simulated;

namespace Estafet.Scheduler;

/// <summary>The clocks that the setting <c>Clock</c> can select. This is the only place that knows
/// all of them.</summary>
internal static class BuiltInClocks
{
    public static IReadOnlyList<ClockOption> All { get; } =
        [SimulatedClock.Option, RealClock.Option];
}
