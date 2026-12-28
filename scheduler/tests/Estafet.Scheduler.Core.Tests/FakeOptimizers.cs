using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Tests;

/// <summary>Finds nothing better, so a test gets the plan of the simple rule.</summary>
internal sealed class NoOptimizer : IScheduleOptimizer
{
    public Checked<SearchResult> Improve(
        PlanningProblem problem, Schedule start, Stability? stability = null, TimeSpan timeUsed = default) =>
        new Checked<SearchResult>.Valid(new SearchResult(start));
}

/// <summary>Writes down how much time the planner used before the search.</summary>
internal sealed class WatchedOptimizer : IScheduleOptimizer
{
    public TimeSpan? TimeUsed { get; private set; }

    public Checked<SearchResult> Improve(
        PlanningProblem problem, Schedule start, Stability? stability = null, TimeSpan timeUsed = default)
    {
        TimeUsed = timeUsed;
        return new Checked<SearchResult>.Valid(new SearchResult(start));
    }
}

/// <summary>Has an error: all movements of a part start together.</summary>
internal sealed class WrongOptimizer : IScheduleOptimizer
{
    public Checked<SearchResult> Improve(
        PlanningProblem problem, Schedule start, Stability? stability = null, TimeSpan timeUsed = default) =>
        FakeSchedules.Change(start, times => new MovementTimes(TimeSpan.Zero, TimeSpan.Zero));
}

/// <summary>Cannot search.</summary>
internal sealed class BrokenOptimizer : IScheduleOptimizer
{
    public Checked<SearchResult> Improve(
        PlanningProblem problem, Schedule start, Stability? stability = null, TimeSpan timeUsed = default) =>
        new Checked<SearchResult>.NotValid("The search is not possible.");
}

/// <summary>Finds a correct plan that starts too late.</summary>
internal sealed class SlowOptimizer : IScheduleOptimizer
{
    private static readonly TimeSpan _delay = TimeSpan.FromMinutes(1);

    public Checked<SearchResult> Improve(
        PlanningProblem problem, Schedule start, Stability? stability = null, TimeSpan timeUsed = default) => FakeSchedules.Change(
        start, times => new MovementTimes(times.Leave + _delay, times.Arrive + _delay));
}

/// <summary>Searches until the test permits the end.</summary>
internal sealed class EndlessOptimizer : IScheduleOptimizer, IDisposable
{
    public SemaphoreSlim Started { get; } = new(0);

    public ManualResetEventSlim End { get; } = new();

    public Checked<SearchResult> Improve(
        PlanningProblem problem, Schedule start, Stability? stability = null, TimeSpan timeUsed = default)
    {
        _ = Started.Release();
        End.Wait();
        return new Checked<SearchResult>.Valid(new SearchResult(start));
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
    public static Checked<SearchResult> Change(
        Schedule schedule, Func<MovementTimes, MovementTimes> change) =>
        new Checked<SearchResult>.Valid(new SearchResult(new Schedule(
        [
            .. schedule.Parts.Select(
                part => part with { Movements = [.. part.Movements.Select(change)] }),
        ])));
}
