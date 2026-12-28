using Estafet.Scheduler.Planning;

namespace Estafet.Scheduler.Tests;

/// <summary>Finds nothing better, so a test gets the plan of the simple rule.</summary>
internal sealed class NoOptimizer : IScheduleOptimizer
{
    public Schedule Improve(PlanningProblem problem, Schedule start) => start;
}

/// <summary>Has an error: all movements of a part start together.</summary>
internal sealed class WrongOptimizer : IScheduleOptimizer
{
    public Schedule Improve(PlanningProblem problem, Schedule start) =>
        FakeSchedules.Change(start, times => new MovementTimes(TimeSpan.Zero, TimeSpan.Zero));
}

/// <summary>Finds a correct plan that starts too late.</summary>
internal sealed class SlowOptimizer : IScheduleOptimizer
{
    private static readonly TimeSpan _delay = TimeSpan.FromMinutes(1);

    public Schedule Improve(PlanningProblem problem, Schedule start) => FakeSchedules.Change(
        start, times => new MovementTimes(times.Leave + _delay, times.Arrive + _delay));
}

/// <summary>Searches until the test permits the end.</summary>
internal sealed class EndlessOptimizer : IScheduleOptimizer, IDisposable
{
    public SemaphoreSlim Started { get; } = new(0);

    public ManualResetEventSlim End { get; } = new();

    public Schedule Improve(PlanningProblem problem, Schedule start)
    {
        _ = Started.Release();
        End.Wait();
        return start;
    }

    public void Dispose()
    {
        Started.Dispose();
        End.Dispose();
    }
}

/// <summary>Changes the times of a schedule.</summary>
internal static class FakeSchedules
{
    public static Schedule Change(Schedule schedule, Func<MovementTimes, MovementTimes> change) => new(
    [
        .. schedule.Parts.Select(part => part with { Movements = [.. part.Movements.Select(change)] }),
    ]);
}
