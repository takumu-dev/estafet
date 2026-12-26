using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Execution;

/// <summary>
/// Sends the orders of a plan to the devices. A step starts when all steps before it are done, also
/// when this is earlier than its planned time.
/// </summary>
/// <param name="devices">The devices of the run.</param>
/// <param name="clock">The clock of the run.</param>
/// <param name="devicesUseClock">The times in the reports of the devices are times of this clock.
/// </param>
/// <param name="events">Gets the events of the run.</param>
internal sealed class Executor(
    DeviceSet devices, IRunClock clock, bool devicesUseClock, RunEventPublisher events)
{
    /// <summary>Order numbers are unique in a run, also when a run has more than one plan.</summary>
    private int _lastOrder;

    /// <summary>Does all steps of a plan.</summary>
    /// <param name="plan">The steps, in the sequence of their start.</param>
    /// <param name="stop">Stops the start of more steps. The active orders continue.</param>
    /// <param name="abort">Stops to follow the active orders.</param>
    public async Task<RunOutcome> ExecuteAsync(
        Plan plan, CancellationToken stop, CancellationToken abort)
    {
        // The first failure of the run. After it, no step starts.
        RunOutcome.Failed? failure = null;
        List<PlannedStep> earlier = [];
        Dictionary<PlannedStep, Task<bool>> steps = [];
        foreach (PlannedStep step in plan.Steps)
        {
            Task<bool>[] before =
                [.. StepSequence.StepsBefore(step, earlier).Select(other => steps[other])];
            steps[step] = ExecuteStepAsync(step, before);
            earlier.Add(step);
        }

        bool[] done = await Task.WhenAll(steps.Values);
        if (failure is not null)
        {
            return failure;
        }

        return done.All(isDone => isDone) ? new RunOutcome.Done() : new RunOutcome.Stopped();

        async Task<bool> ExecuteStepAsync(PlannedStep step, Task<bool>[] before)
        {
            bool[] areDone = await Task.WhenAll(before);
            if (areDone.Contains(false) || failure is not null || stop.IsCancellationRequested)
            {
                return false;
            }

            OrderReport report = await SendOrderAsync(step, abort);
            string? problem = report switch
            {
                { State: OrderState.Failed } => report.Failure ?? "The device gave no reason.",
                { Result: PartResult.Rejected } =>
                    $"The part {step.Part} is rejected, and this factory has no place for it.",
                _ => null,
            };
            if (problem is not null)
            {
                _ = Interlocked.CompareExchange(
                    ref failure, new RunOutcome.Failed(step.Device, problem), null);
            }

            return problem is null;
        }
    }

    private async Task<OrderReport> SendOrderAsync(PlannedStep step, CancellationToken abort)
    {
        int number = Interlocked.Increment(ref _lastOrder);
        events.Publish(new StepStarted(clock.Now, number, step));

        void OnReport(OrderReport report) =>
            events.Publish(new OrderReported(clock.Now, number, step, InTimeOfRun(report)));

        OrderReport last;
        try
        {
            last = step switch
            {
                MoveStep move => await devices.Arms[move.Device].MoveAsync(
                    new MoveOrder(number, move.Part, move.From, move.To), OnReport, abort),
                ProcessStep process => await devices.Machines[process.Device].ProcessAsync(
                    new ProcessOrder(number, process.Part, process.Program), OnReport, abort),
                _ => throw new NotSupportedException($"No device can do the step {step}."),
            };
        }
        catch (OperationCanceledException) when (abort.IsCancellationRequested)
        {
            last = OrderReport.Failed("The scheduler stopped before the order ended.");
            OnReport(last);
        }

        last = InTimeOfRun(last);
        events.Publish(new StepEnded(last.EndedAt ?? clock.Now, number, step, last));
        return last;
    }

    /// <summary>Removes the times of a different clock from a report.</summary>
    private OrderReport InTimeOfRun(OrderReport report) =>
        devicesUseClock ? report : report with { AcceptedAt = null, EndedAt = null };
}
