using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Execution;

/// <summary>
/// Makes a new plan when a late step moves other steps, when a part arrives and when a part is rejected.
/// The search starts one moment after the reason for it. Thus all reports of the same time are in the new
/// plan, and the same run always gives the same plans.
/// </summary>
internal sealed class PlanKeeper : IPlanKeeper
{
    /// <summary>The devices do not wait longer than this for a new plan. The old one then continues.
    /// </summary>
    public static readonly TimeSpan TimeForPlan = TimeSpan.FromSeconds(2);

    /// <summary>The planner gets less time, because the check of the last plan comes after the search.
    /// </summary>
    public static readonly TimeSpan TimeForSearch = TimeSpan.FromSeconds(1.6);

    /// <summary>How long the run continues without a new part when there was no plan in time.</summary>
    private static readonly TimeSpan _pause = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _moment = TimeSpan.FromTicks(1);

    private readonly RunFile _run;
    private readonly PlanUpdater _planner;
    private readonly IRunningClock _clock;
    private readonly RunEventPublisher _events;
    private readonly TimeProvider _realTime;
    private readonly RunProgress _progress;

    /// <summary>The parts that did not arrive, with their times.</summary>
    private readonly Dictionary<string, TimeSpan> _arrivals;

    /// <summary>Why the run needs a new plan, without the late steps.</summary>
    private readonly List<string> _changes = [];

    /// <summary>The parts that were rejected after the last plan. Their steps in it are wrong.</summary>
    private readonly HashSet<string> _rejected = [];

    /// <summary>Why there was no new plan the last time, or null when there was one.</summary>
    private string? _missed;

    /// <summary>When each step must start. A step that starts much later is a reason for a new plan.
    /// </summary>
    private Dictionary<int, TimeSpan> _starts = [];
    private bool _isLate;

    /// <summary>The time after which the search starts, or null when the plan is good.</summary>
    private TimeSpan? _planAfter;
    private int _plan;
    private int _nextStep;

    /// <param name="run">The factory and the scenario.</param>
    /// <param name="first">The first plan.</param>
    /// <param name="planner">Makes the new plans.</param>
    /// <param name="clock">The clock of the run.</param>
    /// <param name="events">Gets the new plans and the reasons for them.</param>
    /// <param name="realTime">The time of the computer.</param>
    public PlanKeeper(
        RunFile run,
        Plan first,
        PlanUpdater planner,
        IRunningClock clock,
        RunEventPublisher events,
        TimeProvider realTime)
    {
        (_run, _planner, _clock, _events, _realTime) = (run, planner, clock, events, realTime);
        _progress = new RunProgress(run);
        _arrivals = run.Parts.Where(part => part.Arrival is not null)
            .ToDictionary(part => part.Name, part => first.MadeAt + part.Arrival!.Value);
        Use(first);
    }

    public bool IsComplete => _arrivals.Count == 0 && _changes.Count == 0;

    public void Start(PlannedStep step, TimeSpan now) => _progress.Start(step, now);

    public void Report(PlannedStep step, OrderReport report) => _progress.Report(step.Number, report);

    public void End(PlannedStep step, OrderReport report, TimeSpan time)
    {
        _progress.Report(step.Number, report);
        _progress.End(step.Number, time);
        if (report.Result is PartResult.Rejected)
        {
            Reject(step.Part, $"The device {step.Device} rejected it.", time);
        }
    }

    public void Arrive(string part, TimeSpan now)
    {
        _progress.Arrive(part);
        _events.Publish(new PartArrived(now, part));
        Change($"The part {part} arrived.", now);
    }

    public TimeSpan? Look(TimeSpan now)
    {
        foreach ((string part, _) in _arrivals.Where(entry => entry.Value <= now).ToArray())
        {
            _ = _arrivals.Remove(part);
            Arrive(part, now);
        }

        FactoryState state = _progress.StateAt(now);
        (string Part, TimeLimit Limit, TimeSpan End)[] waits = [.. WaitsIn(state, now)];
        foreach ((string part, TimeLimit limit, _) in waits.Where(wait => wait.End < now))
        {
            Reject(part, $"It waited too long between {limit.After} and {limit.Before}.", now);
        }

        if (_isLate && _changes.Count == 0 && _progress.Remaining.Count == 0)
        {
            // The late step was the last one, so there is nothing to plan.
            (_isLate, _planAfter) = (false, null);
        }
        else if (!_isLate && MovesOthers(state, now))
        {
            (_isLate, _missed) = (true, null);
            _planAfter ??= now;
        }

        return _arrivals.Values
            .Concat(waits.Where(wait => wait.End >= now).Select(wait => wait.End + _moment))
            .Cast<TimeSpan?>()
            .Append(_progress.NextDelay(now))
            .Append(_planAfter + _moment)
            .Min();
    }

    /// <summary>A rejected part waits for the plan that takes it to the reject place.</summary>
    public bool CanStart(PlannedStep step) => !_rejected.Contains(step.Part);

    public bool NeedsPlan(TimeSpan now) => _planAfter < now;

    public async Task<PlanChange> MakePlanAsync(CancellationToken cancellationToken)
    {
        TimeSpan start = _clock.Now;
        FactoryState state = _progress.StateAt(start);
        PlannedStep[] remaining = [.. _progress.Remaining.Select(step => step.Later(-start))];
        string reason = ReasonFor(state, start);
        _planAfter = null;
        PlanningResult? result = await MakePlanAsync(state, remaining, cancellationToken);
        TimeSpan now = _clock.Now;
        switch (result)
        {
            case PlanningResult.Found found:
                Plan plan = new(
                    _plan + 1, reason, now, [.. found.Best.Steps.Select(step => step.Later(start))]);
                Use(plan);
                _events.Publish(new PlanMade(
                    now,
                    plan,
                    found.Best.Quality,
                    found.SimpleRule?.Quality,
                    found.Error,
                    found.StoppedByTime));
                return new PlanChange.Changed(plan, _progress.Active);
            // Without the rejected part or without any other step, nothing gets better later.
            case PlanningResult.NotPossible(string problem)
                when _rejected.Count > 0 || (remaining.Length == 0 && _progress.Active.Count == 0):
                return new PlanChange.NotPossible(problem);
            case PlanningResult.NotPossible(string problem):
                KeepOldPlan(state, start, problem);
                return new PlanChange.Same();
            default:
                KeepOldPlan(
                    state, start, $"The search needed more than {TimeForPlan.TotalSeconds} seconds.");
                return new PlanChange.Same();
        }
    }

    /// <summary>Returns null when the search needs too much time.</summary>
    private async Task<PlanningResult?> MakePlanAsync(
        FactoryState state, PlannedStep[] remaining, CancellationToken cancellationToken)
    {
        bool runWaits = _clock.StandsStillForWork;
        TimeSpan? timeLimit = runWaits ? null : TimeForSearch;
        Task<PlanningResult> search = Task.Run(
            () => _planner.UpdatePlan(_run, state, remaining, _nextStep, timeLimit), cancellationToken);
        if (runWaits)
        {
            return await search.WaitAsync(cancellationToken);
        }

        try
        {
            return await search.WaitAsync(TimeForPlan, _realTime, cancellationToken);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private void Use(Plan plan)
    {
        _progress.Use(plan, plan.MadeAt);
        // The factory continued during the search, so some steps are already a little later than planned.
        _starts = plan.Steps
            .Zip(Forecast(_progress.StateAt(plan.MadeAt), plan.MadeAt))
            .ToDictionary(
                step => step.First.Number,
                step => PlanTime.Latest(step.First.Start, step.Second.Start));
        _changes.Clear();
        _rejected.Clear();
        (_isLate, _missed) = (false, null);
        _plan = plan.Number;
        _nextStep = plan.Steps.Count == 0 ? _nextStep : plan.Steps[^1].Number + 1;
    }

    /// <summary>The same delay is not a reason for one more search. But a new or a rejected part still
    /// needs a plan, so the search starts again after a pause. The run tells the same reason again only for a
    /// new change or a new delay.</summary>
    private void KeepOldPlan(FactoryState state, TimeSpan start, string reason)
    {
        _starts = Forecast(state, start).ToDictionary(step => step.Number, step => step.Start);
        _isLate = false;
        TimeSpan now = _clock.Now;
        _planAfter = _changes.Count > 0 ? now + _pause : null;
        if (reason != _missed)
        {
            _missed = reason;
            _events.Publish(new PlanMissed(now, reason));
        }
    }

    private void Reject(string part, string reason, TimeSpan now)
    {
        if (_progress.PhaseOf(part) is PartPhase.Rejected)
        {
            return;
        }

        _progress.Reject(part);
        _ = _rejected.Add(part);
        _events.Publish(new PartRejected(now, part, reason));
        Change($"The part {part} is rejected.", now);
    }

    private void Change(string reason, TimeSpan now)
    {
        _changes.Add(reason);
        _missed = null;
        // A change also ends the pause after a search without a plan.
        _planAfter = _planAfter < now ? _planAfter : now;
    }

    private string ReasonFor(FactoryState state, TimeSpan now)
    {
        // A step can also start too late, for example after a slow report. Then no step before it is late.
        PlannedStep? late = _isLate ? _progress.LatestStep(now) : null;
        late ??= _changes.Count == 0 ? Forecast(state, now).MaxBy(DelayOf) : null;
        return string.Join(
            ' ', late is null ? _changes : [$"The part {late.Part} is late at {late.Device}.", .. _changes]);
    }

    /// <summary>Returns true when a late step moves another one by more than the permitted time.
    /// </summary>
    private bool MovesOthers(FactoryState state, TimeSpan now) => Forecast(state, now)
        .Any(step => DelayOf(step) > RunProgress.PermittedDelay);

    /// <summary>Returns how much a step of the forecast is later than in the plan.</summary>
    private TimeSpan DelayOf(PlannedStep step) => step.Start - _starts[step.Number];

    /// <summary>Returns the steps that did not start, with the times that are possible now.</summary>
    private IEnumerable<PlannedStep> Forecast(FactoryState state, TimeSpan now) => PlanForecast
        .Make(_run, state, _progress.Remaining.Select(step => step.Later(-now)))
        .Select(step => step.Later(now));

    /// <summary>Returns the parts that wait for a process with a time limit, and the end of this time.
    /// </summary>
    private IEnumerable<(string Part, TimeLimit Limit, TimeSpan End)> WaitsIn(
        FactoryState state, TimeSpan now) =>
        from part in state.Parts
        where part.LastProcess is not null && part.RemainingSteps.Any()
        let last = _run.Machines.Single(machine => machine.Name == part.LastProcess!.Machine)
        let limit = _run.TimeLimits.FirstOrDefault(limit => limit.After == last.Type
            && limit.Before == part.RemainingSteps.First().MachineType)
        where limit is not null
        select (part.Part.Name, limit, now + part.LastProcess!.End + limit.Maximum);
}
