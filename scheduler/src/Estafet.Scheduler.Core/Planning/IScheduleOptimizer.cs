using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Planning;

/// <summary>Searches for a better schedule.</summary>
internal interface IScheduleOptimizer
{
    /// <summary>Returns a schedule that is better than the first one, or the first one again. An error
    /// of the optimizer is a problem.</summary>
    /// <param name="problem">The ways of the parts.</param>
    /// <param name="start">A complete schedule. It can come from a rule or from an earlier plan.</param>
    Checked<Schedule> Improve(PlanningProblem problem, Schedule start);
}
