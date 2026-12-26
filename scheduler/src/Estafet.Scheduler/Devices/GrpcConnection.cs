using Grpc.Core;

namespace Estafet.Scheduler.Devices;

/// <summary>Knows how the gRPC library reports a problem with a connection.</summary>
internal static class GrpcConnection
{
    /// <summary>
    /// Tells if the connection is the problem, and not a stop of the scheduler. A refused
    /// connection can also come as a cancelled call.
    /// </summary>
    public static bool IsProblem(Exception error, CancellationToken cancellationToken) =>
        error is RpcException
        || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    public static string ReasonOf(Exception error) =>
        error is RpcException call ? call.Status.Detail : "The other program does not answer.";
}
