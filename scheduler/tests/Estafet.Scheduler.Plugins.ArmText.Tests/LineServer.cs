using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Estafet.Scheduler.Plugins.ArmText.Tests;

/// <summary>A TCP server on this computer that answers lines of text. The connections are real ones,
/// because their errors are an important part of the tests.</summary>
internal sealed class LineServer : IAsyncDisposable
{
    private readonly Lock _lock = new();
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<string, string?> _answer;
    private readonly List<string> _requests = [];
    private readonly Task _work;
    private TcpClient? _client;
    private bool _isAway;

    /// <param name="answer">Gets a line without its end, and returns exactly the text to send. Null
    /// closes the connection.</param>
    public LineServer(Func<string, string?> answer)
    {
        _answer = answer;
        _listener.Start();
        _work = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public int Connections { get; private set; }

    /// <summary>All lines, without their ends.</summary>
    public IReadOnlyList<string> Requests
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

    public async ValueTask DisposeAsync()
    {
        Disconnect();
        await _stop.CancelAsync();
        await _work;
        _listener.Dispose();
        _stop.Dispose();
    }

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
                    // As the real arm, the server has one connection at a time.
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
            StringBuilder line = new();
            byte[] next = new byte[1];
            while (!IsAway() && await stream.ReadAsync(next, _stop.Token) == 1)
            {
                _ = line.Append((char)next[0]);
                if (!line.ToString().EndsWith("\r\n", StringComparison.Ordinal))
                {
                    continue;
                }

                string request = line.ToString()[..^2];
                _ = line.Clear();
                lock (_lock)
                {
                    _requests.Add(request);
                }

                if (_answer(request) is not string answer)
                {
                    return;
                }

                await stream.WriteAsync(Encoding.Latin1.GetBytes(answer), _stop.Token);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException
            or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            // The connection is closed.
        }
    }
}
