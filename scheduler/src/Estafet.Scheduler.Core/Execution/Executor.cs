using System.Threading.Channels;
using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Execution;

/// <summary>
/// Sends the orders of a plan to the devices. A step starts when all steps before it are done, also
/// when this is earlier than its planned time. Only a step that starts a time limit waits for its
/// planned time, because the part would wait too long after it. A device gets its orders in the sequence
/// of the plan. A new plan can replace the steps that did not start.
/// </summary>
/// <param name="devices">The devices of the run.</param>
/// <param name="clock">The clock of the run.</param>
/// <param name="numbers">Gives the numbers of the orders.</param>
/// <param name="events">Gets the events of the run.</param>
/// <param name="keeper">Makes the new plans.</param>
/// <param name="spareParts">Gives the parts that a person releases during the run.</param>
/// <param name="limits">Knows how long each step can take.</param>
internal sealed class Executor(
    DeviceSet devices,
    IRunningClock clock,
    OrderNumbers numbers,
    RunEventPublisher events,
    IPlanKeeper keeper,
    SpareParts spareParts,
    StepLimits limits)
{
    private readonly ActiveTransports _transports = new();

    /// <summary>What the executor must look at, in the sequence of its arrival. An entry without a report
    /// only says that it must look at the clock, at the spare parts or at the stop.</summary>
    private readonly Channel<News> _news = Channel.CreateUnbounded<News>(
        new UnboundedChannelOptions { SingleReader = true });

    /// <summary>The steps that did not start.</summary>
    private readonly List<PlannedStep> _waiting = [];

    /// <summary>The numbers of the steps that must end before each step.</summary>
    private readonly Dictionary<int, int[]> _before = [];
    private readonly HashSet<int> _done = [];
    private readonly HashSet<int> _active = [];

    /// <summary>The first failure of the run. After it, no step starts.</summary>
    private RunOutcome.Failed? _failure;

    /// <summary>The step of the first failure. Two devices can fail at the same time, and the run must
    /// then always give the same one as the reason.</summary>
    private (TimeSpan Time, int Number) _failedStep;

    /// <summary>Does all steps of a plan, and of the plans after it. The first steps start before the
    /// first wait.</summary>
    /// <param name="plan">The steps, in the sequence of their start.</param>
    /// <param name="stop">Stops the start of more steps. The active orders continue.</param>
    /// <param name="abort">Stops to follow the active orders, and starts no more steps.</param>
    public async Task<RunEnded> ExecuteAsync(
        Plan plan, CancellationToken stop, CancellationToken abort)
    {
        using var noMoreSteps = CancellationTokenSource.CreateLinkedTokenSource(stop, abort);
        await using CancellationTokenRegistration onStop =
            noMoreSteps.Token.Register(() => _news.Writer.TryWrite(new News()));
        OrderSender sender = new(devices, clock, _transports, events, limits);
        using WakeTimer timer = new(clock, hold => _news.Writer.TryWrite(new News(Hold: hold)));
        // The clock stands still until the released part is in the run.
        spareParts.Open(() => _news.Writer.TryWrite(new News(Hold: clock.Hold())));
        Use(plan, []);
        TimeSpan end = clock.Now;
        Continue();
        while (_active.Count > 0 || timer.IsActive || !spareParts.TryClose())
        {
            News news = await _news.Reader.ReadAsync(CancellationToken.None);
            using IClockHold? hold = news.Hold;
            if (CanContinue() && keeper.NeedsPlan(clock.Now))
            {
                await ChangePlanAsync(noMoreSteps.Token);
            }

            if (news.Report is StepReport report)
            {
                Use(report);
                end = report.Report.IsFinal ? clock.Now : end;
            }

            Continue();
        }

        bool isComplete = _waiting.Count == 0 && keeper.IsComplete;
        RunOutcome outcome = (_failure, isComplete, noMoreSteps.IsCancellationRequested) switch
        {
            (RunOutcome.Failed failure, _, _) => failure,
            (_, true, _) => new RunOutcome.Done(),
            (_, _, true) => new RunOutcome.Stopped(),
            _ => new RunOutcome.Failed(null, "No step can start, but the run is not complete."),
        };
        return new RunEnded(end, outcome);

        bool CanContinue() => _failure is null && !noMoreSteps.IsCancellationRequested;

        void Continue()
        {
            if (!CanContinue())
            {
                spareParts.Close();
            }

            foreach (string part in spareParts.TakeReleased())
            {
                keeper.Arrive(part, clock.Now);
            }

            TimeSpan? next = CanContinue() ? keeper.Look(clock.Now) : null;
            foreach (PlannedStep step in _waiting.Where(IsReady).ToArray())
            {
                if (!CanContinue())
                {
                    break;
                }

                if (step is ProcessStep { StartsOnTime: true } && step.Start > clock.Now)
                {
                    next = next < step.Start ? next : step.Start;
                    continue;
                }

                Start(step, sender, abort);
            }

            // Without a step that is active or waits, there is nothing to look at.
            timer.Set(CanContinue() && (_active.Count > 0 || _waiting.Count > 0 || next is not null)
                ? next
                : null);
        }
    }

    /// <summary>Uses a new plan for all steps that did not start.</summary>
    /// <param name="plan">The new plan.</param>
    /// <param name="active">The steps of earlier plans that a device does now.</param>
    private void Use(Plan plan, IReadOnlyList<PlannedStep> active)
    {
        _waiting.Clear();
        _waiting.AddRange(plan.Steps);
        _before.Clear();
        List<PlannedStep> earlier = [.. active];
        foreach (PlannedStep step in plan.Steps)
        {
            _before[step.Number] =
                [.. StepSequence.StepsBefore(step, earlier).Select(other => other.Number)];
            earlier.Add(step);
        }
    }

    private async Task ChangePlanAsync(CancellationToken cancellationToken)
    {
        try
        {
            switch (await keeper.MakePlanAsync(cancellationToken))
            {
                case PlanChange.Changed(Plan plan, var active):
                    Use(plan, active);
                    break;
                case PlanChange.NotPossible(string reason):
                    _failure = new RunOutcome.Failed(null, reason);
                    break;
                default:
                    break;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The run stops, so it needs no plan.
        }
    }

    private void Use(StepReport news)
    {
        (PlannedStep step, OrderReport report, TimeSpan time, _) = news;
        if (!report.IsFinal)
        {
            keeper.Report(step, report);
            return;
        }

        _ = _active.Remove(step.Number);
        _ = _done.Add(step.Number);
        _transports.End(step, report);
        if (FailureOf(step, report) is RunOutcome.Failed failure
            && (_failure is null || (time, step.Number).CompareTo(_failedStep) < 0))
        {
            (_failure, _failedStep) = (failure, (time, step.Number));
        }

        if (report.State is OrderState.Done)
        {
            keeper.End(step, report, time);
        }
    }

    private bool IsReady(PlannedStep step) =>
        _before[step.Number].All(_done.Contains) && keeper.CanStart(step);

    private void Start(PlannedStep step, OrderSender sender, CancellationToken abort)
    {
        switch (NumberFor(step))
        {
            case Checked<int>.Valid(int number):
                _transports.Start(step, number);
                _ = _waiting.Remove(step);
                _ = _active.Add(step.Number);
                keeper.Start(step, clock.Now);
                _ = SendAsync(number);
                break;
            case Checked<int>.NotValid(string reason):
                _failure = new RunOutcome.Failed(null, reason);
                break;
            default:
                throw new InvalidOperationException("The result of the check is unknown.");
        }

        async Task SendAsync(int number)
        {
            try
            {
                await sender.SendAsync(
                    number, step, report => _news.Writer.TryWrite(new News(report, report.Hold)), abort);
            }
#pragma warning disable CA1031 // An error in the code must end the loop, which then throws it.
            catch (Exception error)
#pragma warning restore CA1031
            {
                _ = _news.Writer.TryComplete(error);
            }
        }
    }

    private Checked<int> NumberFor(PlannedStep step) =>
        _transports.NumberOf(step) is int number
            ? new Checked<int>.Valid(number)
            : numbers.Next();

    private static RunOutcome.Failed? FailureOf(PlannedStep step, OrderReport report) =>
        (step, report) switch
        {
            (_, { State: OrderState.Failed }) => new RunOutcome.Failed(
                step.Device, report.Failure ?? "The device gave no reason."),
            // The next step is for an arm, which must know the place.
            (TransportStep { Task: not TransportTask.ReleaseVehicle }, { Place: null }) =>
                new RunOutcome.Failed(step.Device, "The device did not say where the vehicle is."),
            _ => null,
        };

    /// <summary>A reason to look at the run again.</summary>
    /// <param name="Report">A report about a step, or null.</param>
    /// <param name="Hold">The clock stands still until the executor looked, or null.</param>
    private sealed record News(StepReport? Report = null, IClockHold? Hold = null);
}
