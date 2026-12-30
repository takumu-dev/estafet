using Estafet.Api.Arm.V1;
using Estafet.Scheduler.GrpcConnections;
using Grpc.Core;
using Grpc.Net.Client;

namespace Estafet.Scheduler.Plugins.Ostrimek;

/// <summary>An arm with the API in api/arm-grpc/arm.proto.</summary>
internal sealed class GrpcArm : IArm
{
    private readonly GrpcChannel _channel;
    private readonly Arm.ArmClient _client;
    private readonly ConnectionKeeper _connections;
    private readonly IRunClock _clock;

    public GrpcArm(string name, Uri address, ConnectionKeeper connections, IRunClock clock)
    {
        Name = name;
        _channel = GrpcConnection.Open(address);
        _client = new Arm.ArmClient(_channel);
        _connections = connections;
        _clock = clock;
    }

    public string Name { get; }

    public ValueTask DisposeAsync()
    {
        _channel.Dispose();
        return ValueTask.CompletedTask;
    }

    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) =>
        _connections.WaitUntilAnswerAsync(AnswersAsync, cancellationToken);

    public async Task<OrderReport> MoveAsync(
        MoveOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken)
    {
        using AnswerHold hold = new(_clock);
        return await _connections.FollowAsync(
            async (receive, cancellation) =>
            {
                ConnectionEnd end = await ConnectAsync(order, hold, receive, cancellation);
                if (end is ConnectionEnd.Lost)
                {
                    hold.Ask();
                }

                return end;
            },
            onReport,
            cancellationToken);
    }

    private async Task<bool> AnswersAsync(CancellationToken cancellationToken)
    {
        try
        {
            _ = await _client.GetMoveAsync(
                new GetMoveRequest { Order = 1 }, cancellationToken: cancellationToken);
            return true;
        }
        catch (RpcException error) when (error.StatusCode is StatusCode.NotFound)
        {
            // The arm answers, but it does not know this order. Thus it is ready.
            return true;
        }
        catch (Exception error) when (GrpcConnection.IsProblem(error, cancellationToken))
        {
            return false;
        }
    }

    private async Task<ConnectionEnd> ConnectAsync(
        MoveOrder order,
        AnswerHold hold,
        Action<OrderReport> receive,
        CancellationToken cancellationToken)
    {
        MovePartRequest request = new()
        {
            Order = order.Number,
            Part = order.Part,
            From = order.From,
            To = order.To,
        };
        try
        {
            using AsyncServerStreamingCall<MoveState> call =
                _client.MovePart(request, cancellationToken: cancellationToken);
            await foreach (MoveState state in call.ResponseStream.ReadAllAsync(cancellationToken))
            {
                OrderReport report = Translate(state);
                if (report.IsFinal)
                {
                    return new ConnectionEnd.Ended(report);
                }

                receive(report);
                hold.Answered();
            }

            return new ConnectionEnd.Lost("The arm closed the connection.");
        }
        catch (RpcException error)
            when (error.StatusCode is StatusCode.InvalidArgument or StatusCode.FailedPrecondition)
        {
            return new ConnectionEnd.Ended(OrderReport.Failed(error.Status.Detail));
        }
        catch (Exception error) when (GrpcConnection.IsProblem(error, cancellationToken))
        {
            return new ConnectionEnd.Lost(GrpcConnection.ReasonOf(error));
        }
    }

    private static OrderReport Translate(MoveState state) => new(
        state.State switch
        {
            Estafet.Api.Arm.V1.OrderState.Accepted => OrderState.Accepted,
            Estafet.Api.Arm.V1.OrderState.Running => OrderState.Running,
            Estafet.Api.Arm.V1.OrderState.Done => OrderState.Done,
            _ => OrderState.Failed,
        },
        AcceptedAt: TimeSpan.FromSeconds(state.AcceptedAt),
        EndedAt: state.HasEndedAt ? TimeSpan.FromSeconds(state.EndedAt) : null,
        Detail: state.Phase switch
        {
            Phase.Pick => $"pick {state.Picks}",
            Phase.Carry => "carry",
            Phase.Place => "place",
            Phase.Return => "return",
            _ => null,
        },
        Failure: state.Failure.Length == 0 ? null : state.Failure);
}
