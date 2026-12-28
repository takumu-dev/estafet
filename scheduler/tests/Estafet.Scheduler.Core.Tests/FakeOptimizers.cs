using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Tests;

/// <summary>Finds nothing better, so a test gets the plan of the simple rule.</summary>
internal sealed class NoOptimizer : IScheduleOptimizer
{
    public Checked<Schedule> Improve(PlanningProblem problem, Schedule start) =>
        new Checked<Schedule>.Valid(start);
}

/// <summary>Has an error: all movements of a part start together.</summary>
internal sealed class WrongOptimizer : IScheduleOptimizer
{
    public Checked<Schedule> Improve(PlanningProblem problem, Schedule start) =>
        FakeSchedules.Change(start, times => new MovementTimes(TimeSpan.Zero, TimeSpan.Zero));
}

/// <summary>Cannot search.</summary>
internal sealed class BrokenOptimizer : IScheduleOptimizer
{
    public Checked<Schedule> Improve(PlanningProblem problem, Schedule start) =>
        new Checked<Schedule>.NotValid("The search is not possible.");
}

/// <summary>Finds a correct plan that starts too late.</summary>
internal sealed class SlowOptimizer : IScheduleOptimizer
{
    private static readonly TimeSpan _delay = TimeSpan.FromMinutes(1);

    public Checked<Schedule> Improve(PlanningProblem problem, Schedule start) => FakeSchedules.Change(
        start, times => new MovementTimes(times.Leave + _delay, times.Arrive + _delay));
}

/// <summary>Searches until the test permits the end.</summary>
internal sealed class EndlessOptimizer : IScheduleOptimizer, IDisposable
{
    public SemaphoreSlim Started { get; } = new(0);

    public ManualResetEventSlim End { get; } = new();

    public Checked<Schedule> Improve(PlanningProblem problem, Schedule start)
    {
        _ = Started.Release();
        End.Wait();
        return new Checked<Schedule>.Valid(start);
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
    public static Checked<Schedule> Change(
        Schedule schedule, Func<MovementTimes, MovementTimes> change) =>
        new Checked<Schedule>.Valid(new Schedule(
        [
            .. schedule.Parts.Select(
                part => part with { Movements = [.. part.Movements.Select(change)] }),
        ]));
}
