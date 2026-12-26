using Grpc.Core;
using Grpc.Net.Client;

namespace Estafet.Scheduler.GrpcConnections;

/// <summary>Opens connections with gRPC, and knows how the library reports a problem with one.
/// </summary>
public static class GrpcConnection
{
    private static readonly TimeSpan _reconnectPause = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan _connectLimit = TimeSpan.FromSeconds(5);

    /// <summary>Makes a channel. It connects with the first call.</summary>
    /// <param name="address">The address of the other program.</param>
    public static GrpcChannel Open(Uri address) =>
        GrpcChannel.ForAddress(address, new GrpcChannelOptions
        {
            // The pings find a connection that is open but dead.
            HttpHandler = new SocketsHttpHandler
            {
                ConnectTimeout = _connectLimit,
                KeepAlivePingDelay = _connectLimit,
                KeepAlivePingTimeout = _connectLimit,
            },
            DisposeHttpClient = true,
            ThrowOperationCanceledOnCancellation = true,
            // The library waits up to 2 minutes after a failed connection. That is longer than the
            // limit for an order. The scheduler has its own pause between two connections.
            InitialReconnectBackoff = _reconnectPause,
            MaxReconnectBackoff = _reconnectPause,
        });

    /// <summary>
    /// Tells if the connection is the problem, and not a stop of the scheduler. A refused
    /// connection can also come as a cancelled call, and a message to a program that stops can give
    /// an error of the network.
    /// </summary>
    /// <param name="error">What the library threw.</param>
    /// <param name="cancellationToken">The token of the call.</param>
    public static bool IsProblem(Exception error, CancellationToken cancellationToken) =>
        error is RpcException or IOException
        || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    /// <summary>Returns the reason of a problem with a connection.</summary>
    /// <param name="error">What the library threw.</param>
    public static string ReasonOf(Exception error) =>
        error is RpcException call ? call.Status.Detail : "The other program does not answer.";
}
