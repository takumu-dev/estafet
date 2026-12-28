using System.Globalization;
using Google.OrTools.Sat;

namespace Estafet.Scheduler.Planning;

/// <summary>How long the solver searches.</summary>
/// <param name="Seed">The start number of the random choices.</param>
/// <param name="ProofWork">The limit for the search that can prove that no plan is shorter. The limits of
/// the work are in the units of the solver, which count its work and not its time. Thus the same data
/// gives the same plan on each computer.</param>
/// <param name="ImprovementWork">The limit for the search that makes small changes in a plan.</param>
/// <param name="TimeLimit">Stops the two searches together on a computer that is too slow for the limits
/// of the work.</param>
internal sealed record SearchLimits(
    int Seed, double ProofWork, double ImprovementWork, TimeSpan TimeLimit);

/// <summary>
/// Improves a schedule with the solver CP-SAT. For a small number of parts, a search with one thread
/// usually finds the shortest plan and proves it. If it does not, or if there are more parts, a search
/// with many threads improves the first schedule step by step.
/// </summary>
internal sealed class CpSatOptimizer(SearchLimits limits, TimeProvider time) : IScheduleOptimizer
{
    /// <summary>The number of threads changes the plan, so it does not come from the computer.</summary>
    private const string _improvementSettings =
        "num_workers: 8 interleave_search: true use_lns_only: true";

    private const string _proofSettings = "num_workers: 1 linearization_level: 0";

    public Schedule Improve(PlanningProblem problem, Schedule start)
    {
        long begin = time.GetTimestamp();
        ScheduleModel model = new(problem, start);
        if (model.HasAllSequences
            && Solve(_proofSettings, limits.ProofWork) is (CpSolverStatus.Optimal, Schedule shortest))
        {
            return shortest;
        }

        return Solve(_improvementSettings, limits.ImprovementWork).Schedule;

        (CpSolverStatus Status, Schedule Schedule) Solve(string settings, double work)
        {
            TimeSpan left = limits.TimeLimit - time.GetElapsedTime(begin);
            if (left <= TimeSpan.Zero)
            {
                return (CpSolverStatus.Unknown, start);
            }

            using CpSolver solver = new()
            {
                StringParameters = string.Create(
                    CultureInfo.InvariantCulture,
                    $"""
                    {settings}
                    random_seed: {limits.Seed}
                    max_deterministic_time: {work}
                    max_time_in_seconds: {left.TotalSeconds}
                    # These settings keep the first schedule through the preparation of the solver.
                    keep_all_feasible_solutions_in_presolve: true
                    cp_model_probing_level: 0
                    symmetry_level: 0
                    """),
            };
            CpSolverStatus status = solver.Solve(model.Model);
            return status is CpSolverStatus.Optimal or CpSolverStatus.Feasible
                ? (status, model.Read(solver))
                : (status, start);
        }
    }
}
