using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Estafet.Scheduler.Plugins.Inspection;

/// <summary>An inspection machine with the API in api/inspection/openapi.yaml.</summary>
internal sealed class RestInspectionMachine(
    string name,
    HttpClient http,
    ConnectionKeeper connections,
    IRunClock clock,
    TimeSpan askInterval) : IMachine
{
    private static readonly JsonSerializerOptions _json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false),
        },
    };

    public string Name => name;

    public ValueTask DisposeAsync()
    {
        http.Dispose();
        return ValueTask.CompletedTask;
    }

    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) =>
        connections.WaitUntilAnswerAsync(AnswersAsync, cancellationToken);

    public Task<OrderReport> ProcessAsync(
        ProcessOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        connections.FollowAsync(
            (receive, cancellation) => ConnectAsync(order, receive, cancellation),
            onReport,
            cancellationToken);

    private static Uri OrderAddress(int number) => new($"inspections/{number}", UriKind.Relative);

    private async Task<bool> AnswersAsync(CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response =
                await http.GetAsync(OrderAddress(1), cancellationToken);
            // The machine is ready when it says that it does not know this order.
            return response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound;
        }
        catch (Exception error) when (IsConnectionProblem(error, cancellationToken))
        {
            return false;
        }
    }

    private async Task<ConnectionEnd> ConnectAsync(
        ProcessOrder order, Action<OrderReport> receive, CancellationToken cancellationToken)
    {
        using IClockHold hold = clock.Hold();
        try
        {
            using HttpResponseMessage start = await http.PostAsJsonAsync(
                new Uri("inspections", UriKind.Relative),
                new NewInspection(order.Number, order.Part, order.Program),
                _json,
                cancellationToken);
            ConnectionEnd answer = await ReadAsync(start, cancellationToken);
            while (answer is ConnectionEnd.Ended({ IsFinal: false } report))
            {
                receive(report);
                await hold.WaitUntilAsync(clock.Now + askInterval, cancellationToken);
                using HttpResponseMessage next =
                    await http.GetAsync(OrderAddress(order.Number), cancellationToken);
                answer = await ReadAsync(next, cancellationToken);
            }

            if (answer is ConnectionEnd.Ended(OrderReport last))
            {
                // The scheduler gets the last state before the end of the hold, so that the next step
                // can start at the same time of the run.
                receive(last);
            }

            return answer;
        }
        catch (Exception error) when (IsConnectionProblem(error, cancellationToken))
        {
            return new ConnectionEnd.Lost(error.Message);
        }
    }

    /// <summary>Returns the state in an answer. The state can also be one that is not the last.
    /// </summary>
    private static async Task<ConnectionEnd> ReadAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            Inspection inspection = await ReadBodyAsync<Inspection>(response, cancellationToken);
            return new ConnectionEnd.Ended(new OrderReport(
                inspection.State,
                TimeSpan.FromSeconds(inspection.AcceptedAt),
                inspection.EndedAt is double end ? TimeSpan.FromSeconds(end) : null,
                Failure: inspection.Failure,
                Result: inspection.Result));
        }

        Refusal refusal = await ReadBodyAsync<Refusal>(response, cancellationToken);
        return response.StatusCode is HttpStatusCode.ServiceUnavailable
            ? new ConnectionEnd.Lost(refusal.Message)
            : new ConnectionEnd.Ended(OrderReport.Failed(refusal.Message));
    }

    private static async Task<T> ReadBodyAsync<T>(
        HttpResponseMessage response, CancellationToken cancellationToken) =>
        await response.Content.ReadFromJsonAsync<T>(_json, cancellationToken)
            ?? throw new JsonException("The answer is empty.");

    /// <summary>The time limit of the HTTP client also ends a request as cancelled.</summary>
    private static bool IsConnectionProblem(Exception error, CancellationToken cancellationToken) =>
        error is HttpRequestException or JsonException
        || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    private sealed record NewInspection(int Order, string Part, int Program);

    private sealed record Inspection(
        OrderState State,
        double AcceptedAt,
        double? EndedAt = null,
        PartResult? Result = null,
        string? Failure = null);

    private sealed record Refusal(string Message);
}
