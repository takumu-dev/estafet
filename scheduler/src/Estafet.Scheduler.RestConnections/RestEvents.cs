using System.Net.ServerSentEvents;
using System.Text.Json;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.RestConnections;

/// <summary>An open stream of server-sent events. The disposal closes it.</summary>
/// <typeparam name="T">The form of the data in each event.</typeparam>
public sealed class RestEvents<T> : IAsyncDisposable
{
    private readonly HttpResponseMessage _response;
    private readonly IAsyncEnumerator<SseItem<T>> _events;
    private readonly CancellationToken _cancellationToken;

    internal RestEvents(
        HttpResponseMessage response, Stream body, CancellationToken cancellationToken)
    {
        _response = response;
        _events = SseParser.Create(body, (_, data) => Read(data))
            .EnumerateAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
        _cancellationToken = cancellationToken;
    }

    /// <summary>Waits for the next event. After a lost connection, there are no more events.</summary>
    public async Task<RestAnswer<T>> NextAsync()
    {
        try
        {
            return await _events.MoveNextAsync()
                ? new RestAnswer<T>.Received(_events.Current.Data, _response.StatusCode)
                : new RestAnswer<T>.NotReceived(
                    new ConnectionEnd.Lost("The device closed the connection."));
        }
        catch (Exception error) when (RestConnection.IsProblem(error, _cancellationToken))
        {
            return new RestAnswer<T>.NotReceived(new ConnectionEnd.Lost(error.Message));
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _events.DisposeAsync();
        _response.Dispose();
    }

    private static T Read(ReadOnlySpan<byte> data) =>
        JsonSerializer.Deserialize<T>(data, JsonForm.Options)
            ?? throw new JsonException("The event is empty.");
}
