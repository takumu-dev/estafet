using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Execution;

/// <summary>
/// Sends the orders of a plan to the devices. A step starts when all steps before it are done, also
/// when this is earlier than its planned time. Only a step that starts a time limit waits for its
/// planned time, because the part would wait too long after it. A device gets its orders in the sequence
/// of the plan.
/// </summary>
/// <param name="devices">The devices of the run.</param>
/// <param name="clock">The clock of the run.</param>
/// <param name="numbers">Gives the numbers of the orders.</param>
/// <param name="events">Gets the events of the run.</param>
internal sealed class Executor(
    DeviceSet devices,
    IRunningClock clock,
    OrderNumbers numbers,
    RunEventPublisher events)
{
    private readonly ActiveTransports _transports = new();

    /// <summary>Does all steps of a plan. The first steps start before the first wait.</summary>
    /// <param name="plan">The steps, in the sequence of their start.</param>
    /// <param name="stop">Stops the start of more steps. The active orders continue.</param>
    /// <param name="abort">Stops to follow the active orders, and starts no more steps.</param>
    public async Task<RunEnded> ExecuteAsync(
        Plan plan, CancellationToken stop, CancellationToken abort)
    {
        Dictionary<PlannedStep, PlannedStep[]> before = [];
        foreach (PlannedStep step in plan.Steps)
        {
            before[step] = [.. StepSequence.StepsBefore(step, [.. before.Keys])];
        }

        List<PlannedStep> waiting = [.. plan.Steps];
        HashSet<PlannedStep> done = [];
        List<Task<StepResult>> active = [];
        OrderSequence orders = new();
        // The first failure of the run. After it, no step starts.
        RunOutcome.Failed? failure = null;
        // Ends the waits for a planned time, so that these steps do not start.
        using var noMoreSteps = CancellationTokenSource.CreateLinkedTokenSource(stop, abort);

        StartReadySteps();
        TimeSpan end = clock.Now;
        while (active.Count > 0)
        {
            if (failure is not null)
            {
                await noMoreSteps.CancelAsync();
            }

            Task<StepResult> next = await Task.WhenAny(active);
            _ = active.Remove(next);
            StepResult result = await next;
            using IClockHold hold = result.Hold;
            if (result.Report is not OrderReport report)
            {
                waiting.Add(result.Step);
                continue;
            }

            failure ??= FailureOf(result.Step, report);
            _transports.End(result.Step, report);
            _ = done.Add(result.Step);
            StartReadySteps();
            end = clock.Now;
        }

        RunOutcome complete = waiting.Count == 0 ? new RunOutcome.Done() : new RunOutcome.Stopped();
        return new RunEnded(end, failure ?? complete);

        void StartReadySteps()
        {
            List<PlannedStep> ready = [.. waiting.Where(step => before[step].All(done.Contains))];
            foreach (PlannedStep step in ready)
            {
                if (failure is not null
                    || stop.IsCancellationRequested
                    || abort.IsCancellationRequested)
                {
                    return;
                }

                switch (NumberFor(step))
                {
                    case Checked<int>.Valid(int number):
                        _transports.Start(step, number);
                        _ = waiting.Remove(step);
                        active.Add(ExecuteStepAsync(
                            number, step, orders.Next(step.Device), noMoreSteps.Token, abort));
                        break;
                    case Checked<int>.NotValid(string reason):
                        failure = new RunOutcome.Failed(null, reason);
                        break;
                    default:
                        throw new InvalidOperationException("The result of the check is unknown.");
                }
            }
        }
    }

    private Checked<int> NumberFor(PlannedStep step) =>
        _transports.NumberOf(step) is int number
            ? new Checked<int>.Valid(number)
            : numbers.Next();

    private async Task<StepResult> ExecuteStepAsync(
        int number,
        PlannedStep step,
        OrderSequence.Turn turn,
        CancellationToken noMoreSteps,
        CancellationToken abort)
    {
        // The clock stands still until the device has the order, and again from the last report until
        // the next steps start.
        IClockHold hold = clock.Hold();
        if (step is ProcessStep { StartsOnTime: true })
        {
            await ((Task)hold.WaitUntilAsync(step.Start, noMoreSteps))
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (noMoreSteps.IsCancellationRequested)
            {
                turn.End();
                return new StepResult(step, null, hold);
            }
        }

        await turn.WaitAsync();
        events.Publish(new StepStarted(clock.Now, number, step));

        void OnReport(OrderReport report)
        {
            turn.End();
            IClockHold earlier = hold;
            if (report.IsFinal)
            {
                hold = clock.Hold();
            }
            else
            {
                events.Publish(new OrderReported(clock.Now, number, step, InTimeOfRun(report)));
            }

            clock.CountReport(number);
            earlier.Dispose();
        }

        OrderReport last;
        try
        {
            last = await SendOrderAsync(number, step, OnReport, abort);
        }
        catch (OperationCanceledException) when (abort.IsCancellationRequested)
        {
            last = OrderReport.Failed("The scheduler stopped before the order ended.");
            OnReport(last);
        }

        // A device can also end an order without a report before.
        turn.End();
        last = InTimeOfRun(last);
        if (last.EndedAt is TimeSpan endedAt)
        {
            // The device can get a time, and end its order, before the scheduler gets this time.
            await ((Task)hold.WaitUntilAsync(endedAt, abort))
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        events.Publish(new OrderReported(clock.Now, number, step, last));
        events.Publish(new StepEnded(last.EndedAt ?? clock.Now, number, step, last));
        return new StepResult(step, last, hold);
    }

    private Task<OrderReport> SendOrderAsync(
        int number, PlannedStep step, Action<OrderReport> onReport, CancellationToken abort) =>
        step switch
        {
            MoveStep move => devices.Arms[move.Device].MoveAsync(
                new MoveOrder(
                    number,
                    move.Part,
                    move.From ?? _transports.DockOf(move.Part),
                    move.To ?? _transports.DockOf(move.Part)),
                onReport,
                abort),
            ProcessStep process => devices.Machines[process.Device].ProcessAsync(
                new ProcessOrder(number, process.Part, process.Program), onReport, abort),
            StorageStep storage => SendStorageAsync(number, storage, onReport, abort),
            TransportStep transport => SendTransportAsync(number, transport, onReport, abort),
            _ => throw new NotSupportedException($"No device can do the step {step}."),
        };

    private Task<OrderReport> SendStorageAsync(
        int number, StorageStep step, Action<OrderReport> onReport, CancellationToken abort)
    {
        IStorageRobot robot = devices.StorageRobots[step.Device];
        StorageOrder order = new(number, step.Part, step.Row, step.Column);
        return step.Task switch
        {
            StorageTask.Store => robot.StoreAsync(order, onReport, abort),
            StorageTask.Retrieve => robot.RetrieveAsync(order, onReport, abort),
            _ => throw new NotSupportedException($"No device can do the task {step.Task}."),
        };
    }

    private Task<OrderReport> SendTransportAsync(
        int number, TransportStep step, Action<OrderReport> onReport, CancellationToken abort)
    {
        IFleetManager fleet = devices.FleetManagers[step.Device];
        TransportOrder order = new(number, step.Part, step.StartArea, step.EndArea);
        return step.Task switch
        {
            TransportTask.BringVehicle => fleet.BringVehicleAsync(order, onReport, abort),
            TransportTask.Drive => fleet.DriveAsync(order, onReport, abort),
            TransportTask.ReleaseVehicle => fleet.ReleaseVehicleAsync(order, onReport, abort),
            _ => throw new NotSupportedException($"No device can do the task {step.Task}."),
        };
    }

    private static RunOutcome.Failed? FailureOf(PlannedStep step, OrderReport report) =>
        (step, report) switch
        {
            (_, { State: OrderState.Failed }) => new RunOutcome.Failed(
                step.Device, report.Failure ?? "The device gave no reason."),
            (_, { Result: PartResult.Rejected }) => new RunOutcome.Failed(
                step.Device,
                $"The part {step.Part} is rejected, so the run cannot complete it."),
            // The next step is for an arm, which must know the place.
            (TransportStep { Task: not TransportTask.ReleaseVehicle }, { Place: null }) =>
                new RunOutcome.Failed(step.Device, "The device did not say where the vehicle is."),
            _ => null,
        };

    /// <summary>Removes the times of a different clock from a report.</summary>
    private OrderReport InTimeOfRun(OrderReport report) =>
        clock.DevicesUseIt
            ? report
            : report with { AcceptedAt = null, EndedAt = null, ExpectedEnd = null };

    /// <summary>The end of a step. The hold ends when the next steps are active. There is no report when
    /// the step did not start.</summary>
    private sealed record StepResult(PlannedStep Step, OrderReport? Report, IClockHold Hold);
}
