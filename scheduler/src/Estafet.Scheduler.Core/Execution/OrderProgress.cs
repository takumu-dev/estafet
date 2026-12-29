using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Execution;

/// <summary>
/// Follows the reports of one order. The device can send a report at the same time as the scheduler ends
/// the order. The first final report counts, and all reports after it come too late.
/// </summary>
/// <param name="number">The number of the order.</param>
/// <param name="step">The step.</param>
/// <param name="clock">The clock of the run.</param>
/// <param name="events">Gets the reports before the last one.</param>
/// <param name="onChange">Gets the same reports. The clock stands still until the receiver releases the
/// hold.</param>
internal sealed class OrderProgress(
    int number,
    PlannedStep step,
    IRunningClock clock,
    RunEventPublisher events,
    Action<StepReport> onChange)
{
    private readonly Lock _lock = new();

    /// <summary>The clock stands still until the device has the order, and again from the last report
    /// until the next steps start.</summary>
    private IClockHold _hold = clock.Hold();
    private OrderReport? _last;

    /// <summary>Uses a report of the device.</summary>
    /// <returns>False if it comes too late.</returns>
    public bool Add(OrderReport report)
    {
        lock (_lock)
        {
            IClockHold earlier = _hold;
            bool isInTime = _last is null;
            if (isInTime)
            {
                Use(InTimeOfRun(report));
            }

            clock.CountReport(number);
            if (isInTime)
            {
                earlier.Dispose();
            }

            return isInTime;
        }
    }

    /// <summary>Ends the order.</summary>
    /// <param name="result">The last report, if the device did not send it before.</param>
    /// <returns>The last report, and the hold of the clock for the next steps.</returns>
    public (OrderReport Last, IClockHold Hold) End(OrderReport result)
    {
        lock (_lock)
        {
            if (_last is null)
            {
                IClockHold earlier = _hold;
                (_last, _hold) = (InTimeOfRun(result), clock.Hold());
                earlier.Dispose();
            }

            return (_last, _hold);
        }
    }

    private void Use(OrderReport report)
    {
        if (report.IsFinal)
        {
            (_last, _hold) = (report, clock.Hold());
            return;
        }

        events.Publish(new OrderReported(clock.Now, number, step, report));
        onChange(new StepReport(step, report, clock.Now, clock.Hold()));
    }

    /// <summary>Removes the times of a different clock from a report.</summary>
    private OrderReport InTimeOfRun(OrderReport report) =>
        clock.DevicesUseIt
            ? report
            : report with { AcceptedAt = null, EndedAt = null, ExpectedEnd = null };
}

/// <summary>A report about a step.</summary>
/// <param name="Step">The step.</param>
/// <param name="Report">The report, with times of the run.</param>
/// <param name="Time">When the device made it.</param>
/// <param name="Hold">The clock stands still until the receiver used the report.</param>
internal sealed record StepReport(
    PlannedStep Step, OrderReport Report, TimeSpan Time, IClockHold Hold);
