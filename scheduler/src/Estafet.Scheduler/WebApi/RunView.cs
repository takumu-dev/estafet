using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Planning;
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
    private readonly Dictionary<string, DeviceState> _devices =
        run.Arms.Select(arm => arm.Name)
            .Concat(run.Machines.Select(machine => machine.Name))
            .ToDictionary(name => name, _ => DeviceState.Connecting);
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
                [.. _steps.Values.OrderBy(step => step.Planned.Number)],
                [.. run.Parts.Select(
                    part => new PartMessage(part.Name, part.Type, _partPlaces[part.Name]))],
                [.. _devices.Select(device => new DeviceMessage(device.Key, device.Value))]);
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
                    _devices[device] = DeviceState.Ready;
                    break;
                case PlanMade(_, Plan plan):
                    UsePlan(plan);
                    break;
                case RunStarted(TimeSpan time):
                    _state = Change(_state, RunState.Running, _runChanges);
                    _startedAt = time;
                    break;
                case StepStarted(TimeSpan time, _, PlannedStep step):
                    Start(step, time);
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
                    // The page does not show the reports between the start and the end of a step.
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
        (step as MoveStep)?.From,
        (step as MoveStep)?.To,
        (step as ProcessStep)?.Program,
        step.Start.TotalSeconds,
        step.End.TotalSeconds);

    private void UsePlan(Plan plan)
    {
        _plans.Add(plan);
        _steps.Clear();
        foreach (PlannedStep step in plan.Steps)
        {
            _steps[step.Number] = new StepMessage(
                Translate(step), StepState.Planned, StartedAt: null, EndedAt: null, Failure: null);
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
        _devices[step.Device] = DeviceState.Busy;
        if (step is MoveStep)
        {
            _partPlaces[step.Part] = step.Device;
        }
    }

    private void End(PlannedStep step, TimeSpan time, OrderReport report)
    {
        bool isDone = report.State is OrderState.Done;
        StepMessage before = _steps[step.Number];
        _steps[step.Number] = before with
        {
            State = Change(before.State, isDone ? StepState.Done : StepState.Failed, _stepChanges),
            EndedAt = time.TotalSeconds,
            Failure = report.Failure,
        };
        _devices[step.Device] = DeviceState.Ready;
        if (isDone && step is MoveStep move)
        {
            _partPlaces[step.Part] = move.To;
        }
    }
}
