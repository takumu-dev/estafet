using System.Globalization;
using Estafet.Scheduler.Plugins;
using Google.OrTools.Sat;

namespace Estafet.Scheduler.Planning;

/// <summary>How long the solver searches.</summary>
/// <param name="Seed">The start number of the random choices.</param>
/// <param name="ProofWork">The limit for the search that can prove that no plan is shorter. The limits of
/// the work are in the units of the solver, which count its work and not its time. Thus the same data
/// gives the same plan, if the computer is not too slow.</param>
/// <param name="ImprovementWork">The limit for the search that makes small changes in a plan.</param>
/// <param name="TimeLimit">Stops the two searches together on a computer that is too slow for the limits
/// of the work. The plan is then correct, but the next run can get a different one.</param>
internal sealed record SearchLimits(
    int Seed, double ProofWork, double ImprovementWork, TimeSpan TimeLimit)
{
    private static readonly TimeSpan _standardTime = TimeSpan.FromSeconds(16);

    /// <summary>The limits for the first plan of a run. The user waits less than 20 seconds for it. On a
    /// computer with eight cores, one unit of the first search is approximately four seconds, and one
    /// unit of the second one is approximately two.</summary>
    public static SearchLimits ForFirstPlan(int seed) =>
        new(seed, ProofWork: 1, ImprovementWork: 5, _standardTime);

    /// <summary>The limits for a new plan during a run. No new step starts during the search, so it does
    /// much less work. When the run does not wait for the plan, it gives the search a shorter time. The
    /// earlier plan is a good start: tests showed that ten times more work makes only one of ten plans
    /// better.</summary>
    public static SearchLimits ForNewPlan(int seed) =>
        new(seed, ProofWork: 0.05, ImprovementWork: 0.1, _standardTime)
        {
            HasSmallSteps = true,
        };

    /// <summary>The second search does many small searches, and it looks at its limit of the work only
    /// after a group of them. With small steps, it looks more frequently. A long search is better
    /// without them.</summary>
    public bool HasSmallSteps { get; init; }
}

/// <summary>
/// Improves a schedule with the solver CP-SAT. For a small number of parts, a search with one thread
/// usually finds the shortest plan and proves it. If it does not, or if there are more parts, a search
/// with many threads improves the first schedule step by step.
/// </summary>
internal sealed partial class CpSatOptimizer(
    SearchLimits limits, TimeProvider time, ILogger<CpSatOptimizer> logger) : IScheduleOptimizer
{
    /// <summary>The number of threads changes the plan, so it does not come from the computer.</summary>
    private const string _improvementSettings =
        "num_workers: 8 interleave_search: true use_lns_only: true";

    private const string _smallSteps =
        "interleave_batch_size: 8 lns_initial_deterministic_limit: 0.01";

    private const string _proofSettings = "num_workers: 1 linearization_level: 0";

    public Checked<SearchResult> Improve(
        PlanningProblem problem, Schedule start, Stability? stability = null, TimeSpan? timeLeft = null)
    {
        long begin = time.GetTimestamp();
        TimeSpan timeLimit = timeLeft ?? limits.TimeLimit;
        bool stoppedByTime = false;
        ScheduleModel model = new(problem, start, stability);
        (CpSolverStatus status, Schedule best) = model.HasAllSequences
            ? Solve(model, start, _proofSettings, limits.ProofWork)
            : (CpSolverStatus.Unknown, start);
        if (status is CpSolverStatus.Feasible or CpSolverStatus.Unknown)
        {
            (status, best) = Solve(
                new ScheduleModel(problem, best, stability),
                best,
                limits.HasSmallSteps ? $"{_improvementSettings} {_smallSteps}" : _improvementSettings,
                limits.ImprovementWork);
        }

        if (stoppedByTime)
        {
            LogTimeLimit(timeLimit.TotalSeconds);
        }

        // The start is a correct schedule, so these results are an error in the model.
        return status is CpSolverStatus.Infeasible or CpSolverStatus.ModelInvalid
            ? new Checked<SearchResult>.NotValid($"The solver ended with the result {status}.")
            : new Checked<SearchResult>.Valid(new SearchResult(best, stoppedByTime));

        (CpSolverStatus Status, Schedule Schedule) Solve(
            ScheduleModel model, Schedule first, string settings, double work)
        {
            TimeSpan left = timeLimit - time.GetElapsedTime(begin);
            if (left <= TimeSpan.Zero)
            {
                stoppedByTime = true;
                return (CpSolverStatus.Unknown, first);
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
            CpSolverStatus result = solver.Solve(model.Model);
            // The solver does not say what stopped it. It can stop a little before the time limit, and it
            // can do more work than its limit.
            stoppedByTime |= result is CpSolverStatus.Feasible or CpSolverStatus.Unknown
                && (solver.WallTime() >= left.TotalSeconds
                    || solver.Response?.DeterministicTime < work);
            return result is CpSolverStatus.Optimal or CpSolverStatus.Feasible
                ? (result, model.Read(solver))
                : (result, first);
        }
    }

    [LoggerMessage(
        LogLevel.Warning,
        "The search for the best plan stopped after {Seconds:0.0} seconds, because the computer is slow. "
        + "The same run can get a different plan the next time.")]
    private partial void LogTimeLimit(double seconds);
}
