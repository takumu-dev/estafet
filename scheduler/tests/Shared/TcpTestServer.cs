using System.Net;
using System.Net.Sockets;

namespace Estafet.Scheduler.Plugins.Tests;

/// <summary>A TCP server on this computer that has one answer for each request. The connections are real
/// ones, because their errors are an important part of the tests.</summary>
/// <typeparam name="TRequest">The form of a request.</typeparam>
internal abstract class TcpTestServer<TRequest> : IAsyncDisposable
    where TRequest : class
{
    private readonly Lock _lock = new();
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<TRequest> _requests = [];
    private readonly Task _work;
    private TcpClient? _client;
    private bool _isAway;
    private bool _isSilent;

    protected TcpTestServer()
    {
        _listener.Start();
        _work = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public int Connections { get; private set; }

    public IReadOnlyList<TRequest> Requests
    {
        get
        {
            lock (_lock)
            {
                return [.. _requests];
            }
        }
    }

    public void Disconnect()
    {
        lock (_lock)
        {
            _isAway = true;
            _client?.Dispose();
        }
    }

    public void Reconnect()
    {
        lock (_lock)
        {
            _isAway = false;
        }
    }

    /// <summary>From now on, the server reads the requests and does not answer them.</summary>
    public void ReconnectWithoutAnswers()
    {
        lock (_lock)
        {
            _isSilent = true;
            _isAway = false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Disconnect();
        await _stop.CancelAsync();
        await _work;
        _listener.Dispose();
        _stop.Dispose();
    }

    /// <summary>Reads the next request, or returns null when the client closed the connection.</summary>
    protected abstract Task<TRequest?> ReadAsync(Stream stream, CancellationToken cancellationToken);

    /// <summary>Returns exactly the bytes to send. Null closes the connection.</summary>
    protected abstract byte[]? Answer(TRequest request);

    private bool IsAway()
    {
        lock (_lock)
        {
            return _isAway;
        }
    }

    private async Task AcceptAsync()
    {
        List<Task> connections = [];
        try
        {
            while (true)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token);
                lock (_lock)
                {
                    // As a real device, the server has one connection at a time.
                    _client?.Dispose();
                    _client = client;
                    Connections++;
                }

                connections.Add(TalkAsync(client));
            }
        }
        catch (OperationCanceledException)
        {
            await Task.WhenAll(connections);
        }
    }

    private async Task TalkAsync(TcpClient client)
    {
        using TcpClient connection = client;
        try
        {
            NetworkStream stream = connection.GetStream();
            while (!IsAway() && await ReadAsync(stream, _stop.Token) is TRequest request)
            {
                bool isSilent;
                lock (_lock)
                {
                    _requests.Add(request);
                    isSilent = _isSilent;
                }

                if (isSilent)
                {
                    continue;
                }

                if (Answer(request) is not byte[] answer)
                {
                    return;
                }

                await stream.WriteAsync(answer, _stop.Token);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException
            or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            // The connection is closed.
        }
    }
}
