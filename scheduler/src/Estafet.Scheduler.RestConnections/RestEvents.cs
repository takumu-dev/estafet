using System.Net.ServerSentEvents;
using System.Text.Json;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.RestConnections;

/// <summary>
/// An open stream of server-sent events. The disposal closes it. The device also sends signs of life,
/// because a program that does not work any more can still have open connections.
/// </summary>
/// <typeparam name="T">The form of the data in each event.</typeparam>
public sealed class RestEvents<T> : IAsyncDisposable
{
    private const string _alive = "alive";

    // A device sends a sign of life each 5 seconds.
    private static readonly TimeSpan _silenceLimit = TimeSpan.FromSeconds(15);
    private readonly HttpResponseMessage _response;
    private readonly IAsyncEnumerator<SseItem<T?>> _events;
    private readonly CancellationToken _cancellationToken;
    private readonly CancellationTokenSource _silence;
    private readonly CancellationTokenSource _either;

    internal RestEvents(
        HttpResponseMessage response,
        Stream body,
        TimeProvider realTime,
        CancellationToken cancellationToken)
    {
        _response = response;
        _cancellationToken = cancellationToken;
        _silence = new CancellationTokenSource(Timeout.InfiniteTimeSpan, realTime);
        _either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _silence.Token);
        _events = SseParser.Create(body, Read)
            .EnumerateAsync(_either.Token).GetAsyncEnumerator(_either.Token);
    }

    /// <summary>Waits for the next event. After a lost connection, there are no more events.</summary>
    public async Task<RestAnswer<T>> NextAsync()
    {
        try
        {
            do
            {
                _silence.CancelAfter(_silenceLimit);
                if (!await _events.MoveNextAsync())
                {
                    return NotReceived("The device closed the connection.");
                }
            }
            while (_events.Current.EventType == _alive);

            // Only a sign of life has no data.
            return new RestAnswer<T>.Received(_events.Current.Data!, _response.StatusCode);
        }
        catch (OperationCanceledException) when (_silence.IsCancellationRequested)
        {
            return NotReceived("The device does not answer.");
        }
        catch (Exception error) when (RestConnection.IsProblem(error, _cancellationToken))
        {
            return NotReceived(error.Message);
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _events.DisposeAsync();
        _response.Dispose();
        _either.Dispose();
        _silence.Dispose();
    }

    private static RestAnswer<T>.NotReceived NotReceived(string reason) =>
        new(new ConnectionEnd.Lost(reason));

    private static T? Read(string name, ReadOnlySpan<byte> data) => name == _alive
        ? default
        : JsonSerializer.Deserialize<T>(data, JsonForm.Options)
            ?? throw new JsonException("The event is empty.");
}
