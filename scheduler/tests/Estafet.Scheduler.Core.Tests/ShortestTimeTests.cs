using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

public sealed class ShortestTimeTests
{
    /// <summary>The arm needs 17 seconds for each movement, and the machine needs 20 seconds.</summary>
    [Fact]
    public void One_part_needs_all_its_movements_and_processes() =>
        Assert.Equal(TimeSpan.FromSeconds(54), ShortestTimeOf(Example.Run()));

    /// <summary>The machine is the slowest device. The arm is also busy when a part comes and goes.
    /// </summary>
    [Fact]
    public void The_slowest_device_does_all_its_work_without_a_pause() =>
        Assert.Equal(TimeSpan.FromSeconds(3 * 54), ShortestTimeOf(Example.Run(parts: 3, places: 3)));

    private static TimeSpan ShortestTimeOf(RunFile run) => ShortestTime.For(
        Assert.IsType<Checked<PlanningProblem>.Valid>(RouteFinder.Find(run, FactoryState.AtStart(run))).Value);
}
