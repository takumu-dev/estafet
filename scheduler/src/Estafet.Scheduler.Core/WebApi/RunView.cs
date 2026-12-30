using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.WebApi;

/// <summary>Keeps the state of the run for the web page.</summary>
internal sealed class RunView(RunFile run, IRunClock clock) : IRunObserver, IRunReader
{
    private static readonly HashSet<(RunState From, RunState To)> _runChanges =
    [
        (RunState.Waiting, RunState.Running),
        (RunState.Waiting, RunState.Failed),
        (RunState.Waiting, RunState.Stopped),
        (RunState.Running, RunState.Done),
        (RunState.Running, RunState.Failed),
        (RunState.Running, RunState.Stopped),
    ];

    private static readonly HashSet<(StepState From, StepState To)> _stepChanges =
    [
        (StepState.Planned, StepState.Running),
        (StepState.Running, StepState.Done),
        (StepState.Running, StepState.Failed),
    ];

    private readonly Lock _lock = new();
    private readonly List<Plan> _plans = [];
    private readonly Dictionary<int, StepMessage> _steps = [];
    private readonly Dictionary<string, string> _partPlaces =
        run.Parts.ToDictionary(part => part.Name, part => part.Start);
    private readonly List<MissedPlanMessage> _missedPlans = [];

    /// <summary>The parts that somebody released, or that arrived at their time.</summary>
    private readonly HashSet<string> _arrivedParts = [];

    private readonly Dictionary<string, RejectionMessage> _rejections = [];
    private readonly HashSet<string> _readyDevices = [];
    private readonly Dictionary<string, VehicleUse> _vehicles =
        (run.Fleet?.Vehicles ?? []).ToDictionary(
            vehicle => vehicle.Name, vehicle => new VehicleUse(vehicle.Start));

    /// <summary>The vehicle that does the transport of each part.</summary>
    private readonly Dictionary<string, string> _carriers = [];
    private RunState _state = RunState.Waiting;
    private TimeSpan? _startedAt;
    private TimeSpan? _endedAt;
    private RunErrorMessage? _error;

    public RunMessage Read()
    {
        lock (_lock)
        {
            return new RunMessage(
                run.Run,
                run.Version,
                run.Factory,
                run.Scenario,
                _state,
                clock.Now.TotalSeconds,
                _startedAt?.TotalSeconds,
                _endedAt?.TotalSeconds,
                _error,
                [.. _plans.Select(Translate)],
                [.. _missedPlans],
                [.. _steps.Values.OrderBy(step => step.Planned.Number)],
                [.. run.TimeLimits.Select(limit => new TimeLimitMessage(
                    limit.After,
                    limit.Before,
                    limit.Planned.TotalSeconds,
                    limit.Maximum.TotalSeconds))],
                [.. run.Parts.Select(part => new PartMessage(
                    part.Name,
                    part.Type,
                    StateOf(part),
                    _rejections.GetValueOrDefault(part.Name),
                    _partPlaces[part.Name]))],
                [.. run.Devices.Select(device => new DeviceMessage(
                    device.Name, (device as Machine)?.Type, device.Vendor, device.Model, StateOf(device.Name)))],
                [.. (run.Fleet?.Vehicles ?? []).Select(Translate)]);
        }
    }

    public PlanMessage? ReadPlan(int number)
    {
        lock (_lock)
        {
            return _plans.Where(plan => plan.Number == number).Select(Translate).FirstOrDefault();
        }
    }

    public void Observe(RunEvent runEvent)
    {
        lock (_lock)
        {
            switch (runEvent)
            {
                case DeviceReady(_, string device):
                    _ = _readyDevices.Add(device);
                    break;
                case PlanMade { Plan: Plan plan }:
                    UsePlan(plan);
                    break;
                case PlanMissed(TimeSpan time, string reason):
                    _missedPlans.Add(new MissedPlanMessage(time.TotalSeconds, reason));
                    break;
                case PartArrived(_, string part):
                    _ = _arrivedParts.Add(part);
                    break;
                case PartRejected(TimeSpan time, string part, string reason):
                    _rejections[part] = new RejectionMessage(time.TotalSeconds, reason);
                    break;
                case RunStarted(TimeSpan time):
                    _state = Change(_state, RunState.Running, _runChanges);
                    _startedAt = time;
                    break;
                case StepStarted(TimeSpan time, _, PlannedStep step):
                    Start(step, time);
                    break;
                case OrderReported(_, _, TransportStep step, OrderReport { IsFinal: false } report):
                    Follow(step, report);
                    break;
                case StepEnded(TimeSpan time, _, PlannedStep step, OrderReport report):
                    End(step, time, report);
                    break;
                case RunEnded(TimeSpan time, RunOutcome outcome):
                    _endedAt = time;
                    (RunState end, _error) = outcome switch
                    {
                        RunOutcome.Done => (RunState.Done, null),
                        RunOutcome.Failed failed =>
                            (RunState.Failed, new RunErrorMessage(failed.Device, failed.Reason)),
                        _ => (RunState.Stopped, (RunErrorMessage?)null),
                    };
                    _state = Change(_state, end, _runChanges);
                    break;
                default:
                    // The page does not show the other reports between the start and the end of a step.
                    break;
            }
        }
    }

    /// <summary>Returns the new state. A change that is not in the list is an error in the code.
    /// </summary>
    private static T Change<T>(T from, T to, HashSet<(T From, T To)> permitted)
        where T : struct, Enum =>
        permitted.Contains((from, to))
            ? to
            : throw new InvalidOperationException($"A {typeof(T).Name} cannot go from {from} to {to}.");

    private static PlanMessage Translate(Plan plan) => new(
        plan.Number,
        plan.Reason,
        plan.MadeAt.TotalSeconds,
        [.. plan.Steps.Select(Translate)]);

    private static PlannedStepMessage Translate(PlannedStep step) => new(
        step.Number,
        step.Part,
        step.Device,
        TaskOf(step),
        (step as CarryStep)?.From,
        (step as CarryStep)?.To,
        (step as ProcessStep)?.Program,
        (step as TransportStep)?.StartArea,
        (step as TransportStep)?.EndArea,
        step.Start.TotalSeconds,
        step.End.TotalSeconds);

    private static StepTask TaskOf(PlannedStep step) => step switch
    {
        MoveStep => StepTask.Move,
        ProcessStep => StepTask.Process,
        StorageStep { Task: StorageTask.Store } => StepTask.Store,
        StorageStep { Task: StorageTask.Retrieve } => StepTask.Retrieve,
        TransportStep { Task: TransportTask.BringVehicle } => StepTask.BringVehicle,
        TransportStep { Task: TransportTask.Drive } => StepTask.Drive,
        TransportStep { Task: TransportTask.ReleaseVehicle } => StepTask.ReleaseVehicle,
        _ => throw new NotSupportedException($"The page does not know the step {step}."),
    };

    /// <summary>A part that just arrived has no steps before the next plan.</summary>
    private PartProgress StateOf(Part part)
    {
        if (_rejections.ContainsKey(part.Name))
        {
            return PartProgress.Rejected;
        }

        if ((part.IsSpare || part.Arrival is not null) && !_arrivedParts.Contains(part.Name))
        {
            return part.IsSpare ? PartProgress.Spare : PartProgress.Expected;
        }

        StepMessage[] steps = [.. _steps.Values.Where(step => step.Planned.Part == part.Name)];
        return steps.Length > 0 && steps.All(step => step.State is StepState.Done)
            ? PartProgress.Complete
            : PartProgress.InProcess;
    }

    /// <summary>The fleet manager can do more than one step at the same time.</summary>
    private DeviceState StateOf(string device) =>
        !_readyDevices.Contains(device) ? DeviceState.Connecting
        : _steps.Values.Any(step => step.State is StepState.Running && step.Planned.Device == device)
            ? DeviceState.Busy
        : DeviceState.Ready;

    private VehicleMessage Translate(Vehicle vehicle)
    {
        VehicleUse use = _vehicles[vehicle.Name];
        return new VehicleMessage(
            vehicle.Name,
            vehicle.Vendor,
            vehicle.Model,
            // The fleet manager is ready when its vehicles are ready.
            !_readyDevices.Contains(run.Fleet?.Manager.Name ?? "") ? DeviceState.Connecting
            : use.Part is null ? DeviceState.Ready
            : DeviceState.Busy,
            use.Place,
            use.Part,
            use.ExpectedArrival?.TotalSeconds);
    }

    /// <summary>The steps that started stay, and the new plan replaces all others.</summary>
    private void UsePlan(Plan plan)
    {
        _plans.Add(plan);
        foreach (int number in _steps
            .Where(step => step.Value.State is StepState.Planned)
            .Select(step => step.Key)
            .ToArray())
        {
            _ = _steps.Remove(number);
        }

        foreach (PlannedStep step in plan.Steps)
        {
            _steps[step.Number] = new StepMessage(
                Translate(step),
                plan.Number,
                StepState.Planned,
                StartedAt: null,
                EndedAt: null,
                Failure: null);
        }
    }

    private void Start(PlannedStep step, TimeSpan time)
    {
        StepMessage before = _steps[step.Number];
        _steps[step.Number] = before with
        {
            State = Change(before.State, StepState.Running, _stepChanges),
            StartedAt = time.TotalSeconds,
        };
        if (step is CarryStep)
        {
            _partPlaces[step.Part] = step.Device;
        }
    }

    /// <summary>Keeps which vehicle does a transport, and where it is.</summary>
    private void Follow(TransportStep step, OrderReport report)
    {
        StepMessage before = _steps[step.Number];
        _steps[step.Number] = before with
        {
            ExpectedEnd = report.ExpectedEnd?.TotalSeconds,
            Vehicle = report.Vehicle ?? before.Vehicle,
        };
        if (report.Vehicle is not string vehicle)
        {
            return;
        }

        _carriers[step.Part] = vehicle;
        if (!_vehicles.TryGetValue(vehicle, out VehicleUse? use))
        {
            // The run file does not have this vehicle, so the page does not show it.
            return;
        }

        bool isReleased = step.Task is TransportTask.ReleaseVehicle && report.State is OrderState.Done;
        _vehicles[vehicle] = new VehicleUse(
            report.Place ?? use.Place, isReleased ? null : step.Part, report.ExpectedEnd);
    }

    private void End(PlannedStep step, TimeSpan time, OrderReport report)
    {
        if (step is TransportStep transport)
        {
            Follow(transport, report);
        }

        bool isDone = report.State is OrderState.Done;
        StepMessage before = _steps[step.Number];
        _steps[step.Number] = before with
        {
            State = Change(before.State, isDone ? StepState.Done : StepState.Failed, _stepChanges),
            EndedAt = time.TotalSeconds,
            Failure = report.Failure,
        };
        if (isDone && step is CarryStep carry)
        {
            _partPlaces[step.Part] = carry.To
                ?? _carriers.GetValueOrDefault(step.Part, step.Device);
        }
    }

    /// <summary>What a vehicle does now.</summary>
    private sealed record VehicleUse(
        string Place, string? Part = null, TimeSpan? ExpectedArrival = null);
}
