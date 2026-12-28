using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Planning;

/// <summary>Searches for a better schedule.</summary>
internal interface IScheduleOptimizer
{
    /// <summary>Returns a schedule that is better than the first one, or the first one again. An error
    /// of the optimizer is a problem.</summary>
    /// <param name="problem">The ways of the parts.</param>
    /// <param name="start">A complete schedule. It can come from a rule or from an earlier plan.</param>
    /// <param name="stability">The cost of each change of an earlier plan, or null without one.</param>
    /// <param name="timeUsed">How much of the time for the plan was necessary before the search.</param>
    Checked<SearchResult> Improve(
        PlanningProblem problem, Schedule start, Stability? stability = null, TimeSpan timeUsed = default);
}

/// <summary>What a search found.</summary>
/// <param name="Schedule">The best schedule.</param>
/// <param name="StoppedByTime">The computer was too slow for the full search. Thus the same data can give a
/// different schedule the next time.</param>
internal sealed record SearchResult(Schedule Schedule, bool StoppedByTime = false);
