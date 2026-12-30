using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Execution;

/// <summary>
/// Follows the steps of a run. It knows where each part and each vehicle is, and which steps of the plan
/// did not start. A new plan starts from this state.
/// </summary>
internal sealed class RunProgress
{
    /// <summary>How late a step can be before it counts as late.</summary>
    public static readonly TimeSpan PermittedDelay = TimeSpan.FromSeconds(5);

    /// <summary>A device does not say when a late step ends. The plan then uses an end that is this much
    /// later, and again when this time also passes. It never uses an end after the maximum time of the step.
    /// </summary>
    private static readonly TimeSpan _extraTime = TimeSpan.FromMinutes(1);

    private readonly RunFile _run;

    /// <summary>All steps that started, in the sequence of their start.</summary>
    private readonly List<StartedStep> _started = [];
    private readonly Dictionary<int, StartedStep> _byNumber = [];
    private readonly Dictionary<string, PartPhase> _phases;

    /// <summary>The steps of the plan that did not start.</summary>
    private List<PlannedStep> _remaining = [];

    /// <summary>The real vehicle for each vehicle of the plan. The fleet manager can select a different
    /// one, and the two vehicles then change their places in the rest of the plan.</summary>
    private Dictionary<string, string> _vehicles;

    public RunProgress(RunFile run)
    {
        _run = run;
        _phases = FactoryState.AtStart(run).Parts.ToDictionary(part => part.Part.Name, part => part.Phase);
        _vehicles = SameVehicles();
    }

    /// <summary>The steps of the plan that did not start, with their real vehicles.</summary>
    public IReadOnlyList<PlannedStep> Remaining => [.. _remaining.Select(WithRealVehicle)];

    /// <summary>The steps that a device does now, with their real vehicles.</summary>
    public IReadOnlyList<PlannedStep> Active =>
        [.. _started.Where(started => started.End is null).Select(started => started.Step)];

    public PartPhase PhaseOf(string part) => _phases[part];

    /// <summary>Uses a new plan for all steps that did not start.</summary>
    public void Use(Plan plan, TimeSpan now)
    {
        _remaining = [.. plan.Steps];
        _vehicles = SameVehicles();
        foreach (StartedStep started in _started)
        {
            // The new plan knows the delays until now.
            started.PlannedEnd = started.EndAt(now);
        }
    }

    public void Arrive(string part) => _phases[part] = PartPhase.InProcess;

    public void Reject(string part) => _phases[part] = PartPhase.Rejected;

    public void Start(PlannedStep step, TimeSpan now)
    {
        StartedStep started = new(WithRealVehicle(step), now, step.MaximumTime(_run.LongestDelay));
        _started.Add(started);
        _byNumber.Add(step.Number, started);
        _ = _remaining.RemoveAll(other => other.Number == step.Number);
    }

    /// <summary>Uses a report about a step that a device does now.</summary>
    public void Report(int step, OrderReport report)
    {
        StartedStep started = _byNumber[step];
        started.ExpectedEnd = report.ExpectedEnd ?? started.ExpectedEnd;
        if (started.Step is TransportStep transport
            && report.Vehicle is string vehicle
            && vehicle != transport.Vehicle
            && _vehicles.ContainsValue(vehicle))
        {
            Exchange(transport.Vehicle, vehicle);
        }
    }

    public void End(int step, TimeSpan time) => _byNumber[step].End = time;

    /// <summary>Returns the state of the factory, with times relative to now.</summary>
    public FactoryState StateAt(TimeSpan now)
    {
        var start = FactoryState.AtStart(_run);
        StateChange change = new(start, _phases);
        foreach (StartedStep started in _started)
        {
            change.Do(started.Step, started.EndAt(now) - now);
        }

        return change.State;
    }

    /// <summary>Returns the step with the largest delay since the last plan, or null without a delay.
    /// </summary>
    public PlannedStep? LatestStep(TimeSpan now) => _started
        .Where(started => started.EndAt(now) > started.PlannedEnd)
        .MaxBy(started => started.EndAt(now) - started.PlannedEnd)?.Step;

    /// <summary>Returns the next time when a step without a report becomes late, or null when there is no
    /// such time.</summary>
    public TimeSpan? NextDelay(TimeSpan now) => _started
        .Where(started => started.End is null)
        .Select(started => started.NextDelay(now))
        .Min();

    private void Exchange(string planned, string real)
    {
        foreach ((string name, string vehicle) in _vehicles.ToArray())
        {
            _vehicles[name] = Exchanged(vehicle);
        }

        foreach (StartedStep started in _started.Where(started => started.End is null))
        {
            started.Step = started.Step is TransportStep step
                ? step with { Vehicle = Exchanged(step.Vehicle) }
                : started.Step;
        }

        string Exchanged(string vehicle) =>
            vehicle == planned ? real : vehicle == real ? planned : vehicle;
    }

    private Dictionary<string, string> SameVehicles() =>
        (_run.Fleet?.Vehicles ?? []).ToDictionary(vehicle => vehicle.Name, vehicle => vehicle.Name);

    private PlannedStep WithRealVehicle(PlannedStep step) => step is TransportStep transport
        ? transport with
        {
            Vehicle = _vehicles.GetValueOrDefault(transport.Vehicle, transport.Vehicle),
        }
        : step;

    /// <summary>A step that a device does now, or did.</summary>
    private sealed class StartedStep(PlannedStep step, TimeSpan start, TimeSpan maximum)
    {
        /// <summary>After this time, the step is failed.</summary>
        private readonly TimeSpan _latestEnd = start + maximum;

        public PlannedStep Step { get; set; } = step;

        /// <summary>The end that the last plan knew.</summary>
        public TimeSpan PlannedEnd { get; set; } = start + step.End - step.Start;

        /// <summary>The end from the device, or the planned one.</summary>
        public TimeSpan ExpectedEnd { get; set; } = start + step.End - step.Start;

        /// <summary>The real end, or null before it.</summary>
        public TimeSpan? End { get; set; }

        /// <summary>Returns the best known end.</summary>
        public TimeSpan EndAt(TimeSpan now)
        {
            if (End is TimeSpan end)
            {
                return end;
            }

            TimeSpan expected = EndWithoutLimit(now);
            return expected < _latestEnd ? expected : PlanTime.Latest(_latestEnd, now);
        }

        /// <summary>Returns the next time when the known end can change without a report, or null when this
        /// is not before the latest end.</summary>
        public TimeSpan? NextDelay(TimeSpan now)
        {
            TimeSpan next = now <= ExpectedEnd + PermittedDelay
                ? ExpectedEnd + PermittedDelay + TimeSpan.FromTicks(1)
                : EndWithoutLimit(now);
            return next < _latestEnd ? next : null;
        }

        private TimeSpan EndWithoutLimit(TimeSpan now)
        {
            if (now <= ExpectedEnd + PermittedDelay)
            {
                return now > ExpectedEnd ? now : ExpectedEnd;
            }

            double count = Math.Floor((now - ExpectedEnd) / _extraTime) + 1;
            return ExpectedEnd + (count * _extraTime);
        }
    }
}
