using System.Globalization;
using System.Xml.Linq;

namespace Estafet.Scheduler.Plugins.StorageSoap;

/// <summary>A storage robot with the API in api/storage-soap/storage.wsdl.</summary>
internal sealed class SoapStorageRobot(
    string name,
    SoapConnection soap,
    ConnectionKeeper connections,
    IRunClock clock,
    TimeSpan askInterval) : IStorageRobot
{
    private static readonly XNamespace _storage = "urn:estafet:storage:1";

    public string Name => name;

    public ValueTask DisposeAsync()
    {
        soap.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>The robot is ready when it says that it does not know this order.</summary>
    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) =>
        connections.WaitUntilAnswerAsync(
            async cancellation => await AskAsync(1, cancellation) is not SoapAnswer.Lost,
            cancellationToken);

    public Task<OrderReport> StoreAsync(
        StorageOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        DoAsync("Store", order, onReport, cancellationToken);

    public Task<OrderReport> RetrieveAsync(
        StorageOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        DoAsync("Retrieve", order, onReport, cancellationToken);

    private async Task<OrderReport> DoAsync(
        string operation,
        StorageOrder order,
        Action<OrderReport> onReport,
        CancellationToken cancellationToken)
    {
        // The clock stands still until the answer to each question, also after a lost connection.
        using IClockHold hold = clock.Hold();
        return await connections.FollowAsync(
            (receive, cancellation) => ConnectAsync(operation, order, hold, receive, cancellation),
            onReport,
            cancellationToken);
    }

    private async Task<ConnectionEnd> ConnectAsync(
        string operation,
        StorageOrder order,
        IClockHold hold,
        Action<OrderReport> receive,
        CancellationToken cancellationToken)
    {
        SoapAnswer answer = await CallAsync(
            operation,
            cancellationToken,
            Field("order", order.Number),
            new XElement(_storage + "part", order.Part),
            Field("row", order.Row),
            Field("column", order.Column));
        while (true)
        {
            switch (answer)
            {
                case SoapAnswer.Received(XElement message):
                    if (Translate(message) is not OrderReport report)
                    {
                        return new ConnectionEnd.Lost("The answer of the robot is not valid.");
                    }

                    if (report.IsFinal)
                    {
                        return new ConnectionEnd.Ended(report);
                    }

                    receive(report);
                    break;
                // A robot that is not available can do the same order later.
                case SoapAnswer.Fault(string text, XElement detail)
                    when detail.Element(_storage + "reason")?.Value == "unavailable":
                    return new ConnectionEnd.Lost(text);
                case SoapAnswer.Fault(string text, _):
                    return new ConnectionEnd.Ended(OrderReport.Failed(text));
                case SoapAnswer.Lost(string reason):
                    return new ConnectionEnd.Lost(reason);
                default:
                    throw new InvalidOperationException("The answer is unknown.");
            }

            await hold.WaitUntilAsync(clock.Now + askInterval, cancellationToken);
            answer = await AskAsync(order.Number, cancellationToken);
        }
    }

    private Task<SoapAnswer> AskAsync(int order, CancellationToken cancellationToken) =>
        CallAsync("GetOrder", cancellationToken, Field("order", order));

    private Task<SoapAnswer> CallAsync(
        string operation,
        CancellationToken cancellationToken,
        params ReadOnlySpan<XElement> fields) =>
        soap.CallAsync(
            $"{_storage}/{operation}",
            new XElement(_storage + operation, fields.ToArray()),
            cancellationToken);

    private static XElement Field(string name, int value) =>
        new(_storage + name, value.ToString(CultureInfo.InvariantCulture));

    /// <summary>Returns null when the message does not have the correct form.</summary>
    private static OrderReport? Translate(XElement order)
    {
        OrderState? state = order.Element(_storage + "state")?.Value switch
        {
            "accepted" => OrderState.Accepted,
            "running" => OrderState.Running,
            "done" => OrderState.Done,
            "failed" => OrderState.Failed,
            _ => null,
        };
        TimeSpan? acceptedAt = ReadSeconds(order.Element(_storage + "acceptedAt"));
        XElement? end = order.Element(_storage + "endedAt");
        TimeSpan? endedAt = ReadSeconds(end);
        return state is null || acceptedAt is null || (end is not null && endedAt is null)
            ? null
            : new OrderReport(
                state.Value,
                acceptedAt,
                endedAt,
                Failure: order.Element(_storage + "failure")?.Value);
    }

    private static TimeSpan? ReadSeconds(XElement? field) =>
        double.TryParse(
            field?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)
            && Math.Abs(seconds) < TimeSpan.MaxValue.TotalSeconds
            ? TimeSpan.FromSeconds(seconds)
            : null;
}
