using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.RestConnections;

namespace Acme.Estafet;

/// <summary>Translates the orders of the scheduler into the REST API of the Eye 1.</summary>
internal sealed class InspectionMachine(
    string name,
    RestConnection rest,
    ConnectionKeeper connections,
    IRunClock clock,
    TimeSpan askInterval) : IMachine
{
    /// <summary>The words of the device for the state of an inspection.</summary>
    private enum EyeState
    {
        Busy,
        Good,
        Bad,
        Error,
    }

    public string Name => name;

    public ValueTask DisposeAsync()
    {
        rest.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>The machine is ready when it answers, also when it does not know this inspection.
    /// </summary>
    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) =>
        connections.WaitUntilAnswerAsync(
            cancellation => rest.AnswersAsync("inspections/1", cancellation), cancellationToken);

    public async Task<OrderReport> ProcessAsync(
        ProcessOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken)
    {
        // The clock of a fast run stands still while the plugin asks. It moves only during the wait
        // between two questions.
        using IClockHold hold = clock.Hold();
        return await connections.FollowAsync(
            (receive, cancellation) => FollowAsync(order, hold, receive, cancellation),
            onReport,
            cancellationToken);
    }

    /// <summary>Sends the order on one connection, and asks for its state until it ends. After a lost
    /// connection, <see cref="ConnectionKeeper"/> calls this function again. The machine knows the
    /// number of the order, so it does not start a second inspection.</summary>
    private async Task<ConnectionEnd> FollowAsync(
        ProcessOrder order,
        IClockHold hold,
        Action<OrderReport> receive,
        CancellationToken cancellationToken)
    {
        RestAnswer<Inspection> answer = await rest.PostAsync<Inspection>(
            "inspections", new NewInspection(order.Number, order.Program), cancellationToken);
        while (true)
        {
            switch (answer)
            {
                case RestAnswer<Inspection>.Received(Inspection inspection, _):
                    OrderReport report = Translate(inspection);
                    if (report.IsFinal)
                    {
                        return new ConnectionEnd.Ended(report);
                    }

                    receive(report);
                    break;
                case RestAnswer<Inspection>.NotReceived(ConnectionEnd end):
                    return end;
                default:
                    throw new InvalidOperationException("The answer is unknown.");
            }

            await hold.WaitUntilAsync(clock.Now + askInterval, cancellationToken);
            answer = await rest.GetAsync<Inspection>(
                $"inspections/{order.Number}", cancellationToken);
        }
    }

    private static OrderReport Translate(Inspection inspection) => inspection.State switch
    {
        EyeState.Busy => new OrderReport(OrderState.Running),
        EyeState.Good => new OrderReport(OrderState.Done, Result: PartResult.Accepted),
        EyeState.Bad => new OrderReport(OrderState.Done, Result: PartResult.Rejected),
        _ => OrderReport.Failed(inspection.Message ?? "The machine gave no reason."),
    };

    private sealed record NewInspection(int Number, int Program);

    private sealed record Inspection(EyeState State, string? Message = null);
}
