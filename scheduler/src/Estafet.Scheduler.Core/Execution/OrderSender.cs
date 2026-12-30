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
/// <param name="limits">Knows how long each step can take.</param>
internal sealed class OrderSender(
    DeviceSet devices,
    IRunningClock clock,
    ActiveTransports transports,
    RunEventPublisher events,
    StepLimits limits)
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
        OrderProgress progress = new(number, step, clock, events, onChange);
        OrderSequence.Turn turn = _orders.Next(step.Device);
        events.Publish(new StepStarted(clock.Now, number, step));
        bool canSend = await turn.WaitAsync();
        using StepLimit limit = limits.Start(step);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(abort);

        void OnReport(OrderReport report)
        {
            if (progress.Add(report))
            {
                limit.Accept();
                turn.End(isAnswered: true);
            }
        }

        Task<OrderReport> order = canSend
            ? SendOrderAsync(number, step, OnReport, stop.Token)
            : Task.FromResult(OrderReport.Failed(
                $"The device {step.Device} did not get step {step.Number} of part {step.Part}, because it "
                + "did not accept an order before."));
        (OrderReport last, IClockHold hold) = progress.End(await EndOfAsync(order, limit, abort));
        // The plugin does not follow the order any more, but the device can continue.
        await stop.CancelAsync();
        // The device can end the step too late, and say this before the clock shows it.
        last = last.EndedAt > limit.End ? limit.NotEnded : last;
        TimeSpan end = last.EndedAt ?? clock.Now;
        // The device can get a time, and end its order, before the scheduler gets this time.
        await ((Task)hold.WaitUntilAsync(end, abort))
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        events.Publish(new OrderReported(clock.Now, number, step, last));
        events.Publish(new StepEnded(end, number, step, last));
        onChange(new StepReport(step, last, end, hold));
        // The orders that wait for a silent device end after this one, so the run has the first reason.
        turn.End(isAnswered: canSend && !limit.Reached.IsCompleted);
    }

    /// <summary>Waits for the end of an order. An order without an end is failed.</summary>
    private static async Task<OrderReport> EndOfAsync(
        Task<OrderReport> order, StepLimit limit, CancellationToken abort)
    {
        try
        {
            return await await Task.WhenAny(order, limit.Reached);
        }
        catch (OperationCanceledException) when (abort.IsCancellationRequested)
        {
            return OrderReport.Failed("The scheduler stopped before the order ended.");
        }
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
}
