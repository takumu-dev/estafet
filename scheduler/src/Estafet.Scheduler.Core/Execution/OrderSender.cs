using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Execution;

/// <summary>Sends the order for a step to its device, and follows the order until its end.</summary>
/// <param name="devices">The devices of the run.</param>
/// <param name="clock">The clock of the run.</param>
/// <param name="transports">Knows where the vehicles are.</param>
/// <param name="events">Gets the events of the orders.</param>
internal sealed class OrderSender(
    DeviceSet devices, IRunningClock clock, ActiveTransports transports, RunEventPublisher events)
{
    private readonly OrderSequence _orders = new();

    /// <summary>Sends the order for a step.</summary>
    /// <param name="number">The number of the order.</param>
    /// <param name="step">The step.</param>
    /// <param name="onChange">Gets each report. The clock stands still until the receiver releases the
    /// hold.</param>
    /// <param name="abort">Stops to follow the order.</param>
    public async Task SendAsync(
        int number, PlannedStep step, Action<StepReport> onChange, CancellationToken abort)
    {
        // The clock stands still until the device has the order, and again from the last report until
        // the next steps start.
        IClockHold hold = clock.Hold();
        OrderSequence.Turn turn = _orders.Next(step.Device);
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
                OrderReport inTimeOfRun = InTimeOfRun(report);
                events.Publish(new OrderReported(clock.Now, number, step, inTimeOfRun));
                onChange(new StepReport(step, inTimeOfRun, clock.Now, clock.Hold()));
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

        TimeSpan end = last.EndedAt ?? clock.Now;
        events.Publish(new OrderReported(clock.Now, number, step, last));
        events.Publish(new StepEnded(end, number, step, last));
        onChange(new StepReport(step, last, end, hold));
    }

    private Task<OrderReport> SendOrderAsync(
        int number, PlannedStep step, Action<OrderReport> onReport, CancellationToken abort) =>
        step switch
        {
            MoveStep move => devices.Arms[move.Device].MoveAsync(
                new MoveOrder(
                    number,
                    move.Part,
                    move.From ?? transports.DockOf(move.Part),
                    move.To ?? transports.DockOf(move.Part)),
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
