using System.Net;
using System.Net.Sockets;

namespace Estafet.Scheduler.Plugins.CncOpcUa.Tests;

/// <summary>Stands between a client and a server, and can cut the connections between them. The
/// server does not know this, as with a broken cable.</summary>
internal sealed class TcpRelay : IAsyncDisposable
{
    private readonly Lock _lock = new();
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _work;
    private CancellationTokenSource _cut = new();
    private bool _losesData;

    /// <summary>Opens the port for the clients.</summary>
    /// <param name="findServerPort">Finds the port of the server when the relay has its own one.
    /// </param>
    public TcpRelay(Func<int> findServerPort)
    {
        _listener.Start();
        ServerPort = findServerPort();
        _work = AcceptAsync();
    }

    public int ServerPort { get; }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Cut()
    {
        lock (_lock)
        {
            _cut.Cancel();
        }
    }

    public void Repair()
    {
        lock (_lock)
        {
            if (_cut.IsCancellationRequested)
            {
                _cut.Dispose();
                _cut = new();
            }
        }
    }

    /// <summary>From now on, the clients can connect, but no data goes through.</summary>
    public void RepairWithoutData()
    {
        lock (_lock)
        {
            _losesData = true;
        }

        Repair();
    }

    public async ValueTask DisposeAsync()
    {
        Cut();
        await _stop.CancelAsync();
        _listener.Dispose();
        await _work;
        _cut.Dispose();
        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        List<Task> connections = [];
        try
        {
            while (true)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token);
                CancellationToken cut;
                bool losesData;
                lock (_lock)
                {
                    cut = _cut.Token;
                    losesData = _losesData;
                }

                connections.Add(losesData ? HoldAsync(client, cut) : ConnectAsync(client, cut));
            }
        }
        catch (OperationCanceledException)
        {
            await Task.WhenAll(connections);
        }
    }

    private static async Task HoldAsync(TcpClient client, CancellationToken cut)
    {
        using TcpClient near = client;
        await Task.Delay(Timeout.Infinite, cut)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private async Task ConnectAsync(TcpClient client, CancellationToken cut)
    {
        using TcpClient near = client;
        using TcpClient far = new();
        try
        {
            await far.ConnectAsync(IPAddress.Loopback, ServerPort, cut);
            // The end of one direction closes the two connections.
            _ = await Task.WhenAny(
                near.GetStream().CopyToAsync(far.GetStream(), cut),
                far.GetStream().CopyToAsync(near.GetStream(), cut));
        }
        catch (Exception error)
            when (error is OperationCanceledException or IOException or SocketException)
        {
            // The client sees a closed connection.
        }
    }
}
