using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.RestConnections;

/// <summary>
/// Speaks to a device with a REST API. It knows the rules that are the same for all these APIs: the
/// form of the JSON, the time limit of a request, the form of a refusal, and the errors that a new
/// connection can repair.
/// </summary>
/// <param name="http">The client with the address of the device. The disposal also disposes it.
/// </param>
/// <param name="realTime">The time of the computer.</param>
public sealed class RestConnection(HttpClient http, TimeProvider realTime) : IDisposable
{
    private const int _probeSeconds = 5;
    private const int _probes = 3;
    private static readonly TimeSpan _requestLimit = TimeSpan.FromSeconds(5);

    /// <summary>Makes a connection object. It connects with the first request.</summary>
    /// <param name="address">The address of the device.</param>
    /// <param name="realTime">The time of the computer.</param>
    public static RestConnection Open(Uri address, TimeProvider realTime)
    {
#pragma warning disable CA2000 // The client disposes the handler, and the caller gets the client.
        SocketsHttpHandler handler = new() { ConnectCallback = ConnectAsync };
        return new RestConnection(
            new HttpClient(handler) { BaseAddress = address, Timeout = _requestLimit }, realTime);
#pragma warning restore CA2000
    }

    /// <inheritdoc/>
    public void Dispose() => http.Dispose();

    /// <summary>Tells if the device answers. It can also say that it does not have this data.
    /// </summary>
    /// <param name="path">The path of some data.</param>
    /// <param name="cancellationToken">Ends the question.</param>
    public async Task<bool> AnswersAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response =
                await http.GetAsync(Relative(path), cancellationToken);
            return response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound;
        }
        catch (Exception error) when (IsProblem(error, cancellationToken))
        {
            return false;
        }
    }

    /// <summary>Reads data.</summary>
    /// <typeparam name="T">The form of the data.</typeparam>
    /// <param name="path">The path of the data.</param>
    /// <param name="cancellationToken">Ends the question.</param>
    public Task<RestAnswer<T>> GetAsync<T>(string path, CancellationToken cancellationToken) =>
        AskAsync<T>(() => http.GetAsync(Relative(path), cancellationToken), cancellationToken);

    /// <summary>Asks for work, or sends a message.</summary>
    /// <typeparam name="T">The form of the answer.</typeparam>
    /// <param name="path">The path for the request.</param>
    /// <param name="body">The data of the request, or null if the path says all.</param>
    /// <param name="cancellationToken">Ends the question. The device can have the request.</param>
    public async Task<RestAnswer<T>> PostAsync<T>(
        string path, object? body, CancellationToken cancellationToken)
    {
        using JsonContent? content =
            body is null ? null : JsonContent.Create(body, options: JsonForm.Options);
        return await AskAsync<T>(
            () => http.PostAsync(Relative(path), content, cancellationToken), cancellationToken);
    }

    /// <summary>Opens a stream of server-sent events. It has all events after this moment.</summary>
    /// <typeparam name="T">The form of the data in each event.</typeparam>
    /// <param name="path">The path of the events.</param>
    /// <param name="cancellationToken">Ends the question, and later the stream.</param>
    public async Task<RestAnswer<RestEvents<T>>> OpenEventsAsync<T>(
        string path, CancellationToken cancellationToken)
    {
        HttpResponseMessage? response = null;
        try
        {
            // The time limit of the client is only for the start of the answer.
            response = await http.GetAsync(
                Relative(path), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new RestAnswer<RestEvents<T>>.NotReceived(
                    await ReadRefusalAsync(response, cancellationToken));
            }

            Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
#pragma warning disable CA2000 // The caller gets the events, and disposes them.
            RestEvents<T> events = new(response, body, realTime, cancellationToken);
#pragma warning restore CA2000
            HttpStatusCode status = response.StatusCode;
            response = null;
            return new RestAnswer<RestEvents<T>>.Received(events, status);
        }
        catch (Exception error) when (IsProblem(error, cancellationToken))
        {
            return new RestAnswer<RestEvents<T>>.NotReceived(new ConnectionEnd.Lost(error.Message));
        }
        finally
        {
            response?.Dispose();
        }
    }

    /// <summary>
    /// Tells if the connection is the problem, and not a stop of the scheduler. The time limit of the
    /// HTTP client also ends a request as cancelled.
    /// </summary>
    internal static bool IsProblem(Exception error, CancellationToken cancellationToken) =>
        error is HttpRequestException or IOException or JsonException
        || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    private static Uri Relative(string path) => new(path, UriKind.Relative);

    private static async Task<RestAnswer<T>> AskAsync<T>(
        Func<Task<HttpResponseMessage>> ask, CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await ask();
            return response.IsSuccessStatusCode
                ? new RestAnswer<T>.Received(
                    await ReadBodyAsync<T>(response, cancellationToken), response.StatusCode)
                : new RestAnswer<T>.NotReceived(await ReadRefusalAsync(response, cancellationToken));
        }
        catch (Exception error) when (IsProblem(error, cancellationToken))
        {
            return new RestAnswer<T>.NotReceived(new ConnectionEnd.Lost(error.Message));
        }
    }

    /// <summary>A device that is not available can do the same order later.</summary>
    private static async Task<ConnectionEnd> ReadRefusalAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        Refusal refusal = await ReadBodyAsync<Refusal>(response, cancellationToken);
        return response.StatusCode is HttpStatusCode.ServiceUnavailable
            ? new ConnectionEnd.Lost(refusal.Message)
            : new ConnectionEnd.Ended(OrderReport.Failed(refusal.Message));
    }

    private static async Task<T> ReadBodyAsync<T>(
        HttpResponseMessage response, CancellationToken cancellationToken) =>
        await response.Content.ReadFromJsonAsync<T>(JsonForm.Options, cancellationToken)
            ?? throw new JsonException("The answer is empty.");

    /// <summary>The probes of the network find a stream of events that is open but dead.</summary>
    private static async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
#pragma warning disable CA2000 // The stream owns the socket, and an error disposes it.
        Socket socket = new(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
#pragma warning restore CA2000
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(
                SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, _probeSeconds);
            socket.SetSocketOption(
                SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, _probeSeconds);
            socket.SetSocketOption(
                SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, _probes);
            await socket.ConnectAsync(context.DnsEndPoint, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

#pragma warning disable CA1812 // The JSON library makes the objects.
    private sealed record Refusal(string Message);
#pragma warning restore CA1812
}
