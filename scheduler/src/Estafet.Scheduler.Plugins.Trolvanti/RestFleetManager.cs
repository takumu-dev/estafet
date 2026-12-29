using System.Net;
using Estafet.Scheduler.RestConnections;

namespace Estafet.Scheduler.Plugins.Trolvanti;

/// <summary>A fleet manager with the API in api/fleet/openapi.yaml.</summary>
internal sealed class RestFleetManager(
    string name, RestConnection rest, ConnectionKeeper connections, IRunClock clock) : IFleetManager
{
    public string Name => name;

    public ValueTask DisposeAsync()
    {
        rest.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>The program is ready when it says that it does not know this order.</summary>
    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) =>
        connections.WaitUntilAnswerAsync(
            cancellation => rest.AnswersAsync("transports/1", cancellation), cancellationToken);

    public Task<OrderReport> BringVehicleAsync(
        TransportOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        FollowAsync(
            new Request(
                order.Number,
                "transports",
                new NewTransport(order.Number, order.Part, order.StartArea, order.EndArea),
                TransportState.AtStart),
            onReport,
            cancellationToken);

    public Task<OrderReport> DriveAsync(
        TransportOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        FollowAsync(
            new Request(
                order.Number, $"transports/{order.Number}/loaded", null, TransportState.AtEnd),
            onReport,
            cancellationToken);

    public Task<OrderReport> ReleaseVehicleAsync(
        TransportOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        FollowAsync(
            new Request(
                order.Number, $"transports/{order.Number}/unloaded", null, TransportState.Completed),
            onReport,
            cancellationToken);

    private async Task<OrderReport> FollowAsync(
        Request request, Action<OrderReport> onReport, CancellationToken cancellationToken)
    {
        using AnswerHold hold = new(clock);
        return await connections.FollowAsync(
            async (receive, cancellation) =>
            {
                ConnectionEnd end = await ConnectAsync(request, hold, receive, cancellation);
                if (end is ConnectionEnd.Lost)
                {
                    hold.Ask();
                }

                return end;
            },
            onReport,
            cancellationToken);
    }

    private async Task<ConnectionEnd> ConnectAsync(
        Request request,
        AnswerHold hold,
        Action<OrderReport> receive,
        CancellationToken cancellationToken)
    {
        // The events have no past, so the stream must be open before the request.
        RestAnswer<RestEvents<Transport>> opened =
            await rest.OpenEventsAsync<Transport>("events", cancellationToken);
        if (opened is not RestAnswer<RestEvents<Transport>>.Received(RestEvents<Transport> events, _))
        {
            return EndOf(opened);
        }

        await using (events)
        {
            RestAnswer<Transport> news =
                await rest.PostAsync<Transport>(request.Path, request.Body, cancellationToken);
            while (news is RestAnswer<Transport>.Received(Transport transport, HttpStatusCode status))
            {
                // The answer to a new request is not news, because the events have the same states. The
                // clock counts the reports, so each event is one report. A repeated request has no
                // event.
                if (transport.Order == request.Order
                    && status is not (HttpStatusCode.Created or HttpStatusCode.Accepted))
                {
                    OrderReport report = Translate(transport, request.Goal);
                    if (report.IsFinal)
                    {
                        return new ConnectionEnd.Ended(report);
                    }

                    receive(report);
                    hold.Answered();
                }

                news = await events.NextAsync();
            }

            return EndOf(news);
        }
    }

    private static ConnectionEnd EndOf<T>(RestAnswer<T> answer) =>
        answer is RestAnswer<T>.NotReceived(ConnectionEnd end)
            ? end
            : throw new InvalidOperationException("The answer is unknown.");

    /// <summary>Returns the state of one step of a transport.</summary>
    /// <param name="transport">The transport.</param>
    /// <param name="goal">The state that ends the step.</param>
    private static OrderReport Translate(Transport transport, TransportState goal)
    {
        OrderState state = transport.State switch
        {
            TransportState.Failed => OrderState.Failed,
            TransportState other when other >= goal => OrderState.Done,
            TransportState.Accepted => OrderState.Accepted,
            _ => OrderState.Running,
        };
        return new OrderReport(
            state,
            transport.AcceptedAt,
            state is OrderState.Done or OrderState.Failed ? transport.ChangedAt : null,
            DetailOf(transport.State),
            transport.Failure,
            ExpectedEnd: transport.ExpectedArrival,
            Vehicle: transport.Vehicle,
            Place: transport.Dock);
    }

    private static string? DetailOf(TransportState state) => state switch
    {
        TransportState.Accepted => "wait for a vehicle",
        TransportState.ToStart => "drive to the start",
        TransportState.Loaded => "wait for a free way",
        TransportState.ToEnd => "drive to the end",
        TransportState.Unloaded => "check the tray",
        _ => null,
    };

    /// <summary>The states of a transport. Without a failure, each one comes after the one before.
    /// </summary>
    private enum TransportState
    {
        Accepted,
        ToStart,
        AtStart,
        Loaded,
        ToEnd,
        AtEnd,
        Unloaded,
        Completed,
        Failed,
    }

    /// <summary>One step of a transport.</summary>
    /// <param name="Order">The number of the transport.</param>
    /// <param name="Path">The path of the request that starts the step.</param>
    /// <param name="Body">The data of this request, if it has some.</param>
    /// <param name="Goal">The state that ends the step.</param>
    private sealed record Request(int Order, string Path, NewTransport? Body, TransportState Goal);

    private sealed record NewTransport(int Order, string Part, string StartArea, string EndArea);

    private sealed record Transport(
        int Order,
        TransportState State,
        TimeSpan AcceptedAt,
        TimeSpan ChangedAt,
        string? Vehicle = null,
        string? Dock = null,
        TimeSpan? ExpectedArrival = null,
        string? Failure = null);
}
