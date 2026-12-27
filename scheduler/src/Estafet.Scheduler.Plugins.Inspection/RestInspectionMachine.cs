using Estafet.Scheduler.RestConnections;

namespace Estafet.Scheduler.Plugins.Inspection;

/// <summary>An inspection machine with the API in api/inspection/openapi.yaml.</summary>
internal sealed class RestInspectionMachine(
    string name,
    RestConnection rest,
    ConnectionKeeper connections,
    IRunClock clock,
    TimeSpan askInterval) : IMachine
{
    public string Name => name;

    public ValueTask DisposeAsync()
    {
        rest.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>The machine is ready when it says that it does not know this order.</summary>
    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) =>
        connections.WaitUntilAnswerAsync(
            cancellation => rest.AnswersAsync("inspections/1", cancellation), cancellationToken);

    public async Task<OrderReport> ProcessAsync(
        ProcessOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken)
    {
        // The clock stands still until the answer to each question, also after a lost connection.
        using IClockHold hold = clock.Hold();
        return await connections.FollowAsync(
            (receive, cancellation) => ConnectAsync(order, hold, receive, cancellation),
            onReport,
            cancellationToken);
    }

    private async Task<ConnectionEnd> ConnectAsync(
        ProcessOrder order,
        IClockHold hold,
        Action<OrderReport> receive,
        CancellationToken cancellationToken)
    {
        RestAnswer<Inspection> answer = await rest.PostAsync<Inspection>(
            "inspections",
            new NewInspection(order.Number, order.Part, order.Program),
            cancellationToken);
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

    private static OrderReport Translate(Inspection inspection) => new(
        inspection.State,
        inspection.AcceptedAt,
        inspection.EndedAt,
        Failure: inspection.Failure,
        Result: inspection.Result);

    private sealed record NewInspection(int Order, string Part, int Program);

    private sealed record Inspection(
        OrderState State,
        TimeSpan AcceptedAt,
        TimeSpan? EndedAt = null,
        PartResult? Result = null,
        string? Failure = null);
}
