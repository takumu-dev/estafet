using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Execution;

/// <summary>
/// Sends the orders of a plan to the devices. A step starts when all steps before it are done, also
/// when this is earlier than its planned time.
/// </summary>
/// <param name="devices">The devices of the run.</param>
/// <param name="clock">The clock of the run.</param>
/// <param name="numbers">Gives the numbers of the orders.</param>
/// <param name="events">Gets the events of the run.</param>
internal sealed class Executor(
    DeviceSet devices, IRunningClock clock, OrderNumbers numbers, RunEventPublisher events)
{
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
        // The first failure of the run. After it, no step starts.
        RunOutcome.Failed? failure = null;

        StartReadySteps();
        TimeSpan end = clock.Now;
        while (active.Count > 0)
        {
            Task<StepResult> next = await Task.WhenAny(active);
            _ = active.Remove(next);
            StepResult result = await next;
            using IClockHold hold = result.Hold;
            failure ??= result.Failure;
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

                switch (numbers.Next())
                {
                    case Checked<int>.Valid(int number):
                        _ = waiting.Remove(step);
                        active.Add(ExecuteStepAsync(number, step, abort));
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

    private async Task<StepResult> ExecuteStepAsync(
        int number, PlannedStep step, CancellationToken abort)
    {
        // The clock stands still until the device has the order, and again from the last report until
        // the next steps start.
        IClockHold hold = clock.Hold();
        events.Publish(new StepStarted(clock.Now, number, step));

        void OnReport(OrderReport report)
        {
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

        last = InTimeOfRun(last);
        if (last.EndedAt is TimeSpan endedAt)
        {
            // The device can get a time, and end its order, before the scheduler gets this time.
            await ((Task)hold.WaitUntilAsync(endedAt, abort))
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        events.Publish(new OrderReported(clock.Now, number, step, last));
        events.Publish(new StepEnded(last.EndedAt ?? clock.Now, number, step, last));
        return new StepResult(step, FailureOf(step, last), hold);
    }

    private Task<OrderReport> SendOrderAsync(
        int number, PlannedStep step, Action<OrderReport> onReport, CancellationToken abort) =>
        step switch
        {
            MoveStep move => devices.Arms[move.Device].MoveAsync(
                new MoveOrder(number, move.Part, move.From, move.To), onReport, abort),
            ProcessStep process => devices.Machines[process.Device].ProcessAsync(
                new ProcessOrder(number, process.Part, process.Program), onReport, abort),
            _ => throw new NotSupportedException($"No device can do the step {step}."),
        };

    private static RunOutcome.Failed? FailureOf(PlannedStep step, OrderReport report) =>
        report switch
        {
            { State: OrderState.Failed } => new RunOutcome.Failed(
                step.Device, report.Failure ?? "The device gave no reason."),
            { Result: PartResult.Rejected } => new RunOutcome.Failed(
                step.Device,
                $"The part {step.Part} is rejected, and this factory has no place for it."),
            _ => null,
        };

    /// <summary>Removes the times of a different clock from a report.</summary>
    private OrderReport InTimeOfRun(OrderReport report) =>
        clock.DevicesUseIt ? report : report with { AcceptedAt = null, EndedAt = null };

    /// <summary>The end of a step. The hold ends when the next steps are active.</summary>
    private sealed record StepResult(PlannedStep Step, RunOutcome.Failed? Failure, IClockHold Hold);
}
