using Estafet.Api.Arm.V1;
using Estafet.Scheduler.Devices;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OrderState = Estafet.Scheduler.Devices.OrderState;
using WireState = Estafet.Api.Arm.V1.OrderState;

namespace Estafet.Scheduler.Tests;

/// <summary>The adapter speaks the API in api/arm-grpc/arm.proto with a server of the test.</summary>
public sealed class GrpcArmTests : IAsyncLifetime
{
    private static readonly MoveOrder _order = new(7, "B1", "waiting-1", "inspection-1");
    private readonly FakeArm _fake = new();
    private readonly List<OrderReport> _reports = [];
    private WebApplication? _server;
    private GrpcChannel? _channel;
    private GrpcArm? _arm;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private GrpcArm Adapter => _arm ?? throw new InvalidOperationException("Not started.");

    public async ValueTask InitializeAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        _ = builder.WebHost.UseTestServer();
        builder.Configuration["AllowedHosts"] = "*";
        _ = builder.Logging.ClearProviders();
        _ = builder.Services.AddSingleton(_fake).AddGrpc();
        _server = builder.Build();
        _ = _server.MapGrpcService<FakeArm>();
        await _server.StartAsync(Cancellation);
        _channel = GrpcChannel.ForAddress("http://arm-2", new GrpcChannelOptions
        {
            HttpHandler = _server.GetTestServer().CreateHandler(),
            ThrowOperationCanceledOnCancellation = true,
        });
        _arm = new GrpcArm(
            "arm-2", new Arm.ArmClient(_channel), new ConnectionKeeper(TimeProvider.System));
    }

    public async ValueTask DisposeAsync()
    {
        _channel?.Dispose();
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }
    }

    [Fact]
    public async Task The_states_of_the_arm_become_reports()
    {
        _fake.Connections.Enqueue(
        [
            new MoveState { State = WireState.Accepted, AcceptedAt = 5 },
            new MoveState
            {
                State = WireState.Running, Phase = Phase.Pick, Picks = 2, AcceptedAt = 5,
            },
            new MoveState
            {
                State = WireState.Done, Phase = Phase.Return, AcceptedAt = 5, EndedAt = 18.5,
            },
        ]);

        OrderReport last = await MoveAsync();

        var start = TimeSpan.FromSeconds(5);
        Assert.Equal(
            [
                new OrderReport(OrderState.Accepted, start),
                new OrderReport(OrderState.Running, start, Detail: "pick 2"),
                new OrderReport(
                    OrderState.Done, start, TimeSpan.FromSeconds(18.5), Detail: "return"),
            ],
            _reports);
        Assert.Equal(_reports[^1], last);
        MovePartRequest request = Assert.Single(_fake.Requests);
        Assert.Equal(
            new MovePartRequest
            {
                Order = 7,
                Part = "B1",
                From = "waiting-1",
                To = "inspection-1",
            },
            request);
    }

    [Fact]
    public async Task The_adapter_sends_the_same_order_number_again_after_a_lost_connection()
    {
        _fake.Connections.Enqueue([new MoveState { State = WireState.Running }]);
        _fake.Connections.Enqueue([new MoveState { State = WireState.Done }]);

        OrderReport last = await MoveAsync();

        Assert.Equal(OrderState.Done, last.State);
        Assert.Equal([7, 7], _fake.Requests.Select(request => request.Order));
    }

    [Theory]
    [InlineData(StatusCode.FailedPrecondition)]
    [InlineData(StatusCode.InvalidArgument)]
    public async Task A_refused_order_is_failed_with_the_reason_of_the_arm(StatusCode code)
    {
        _fake.Refusal = new Status(code, "The arm is busy with the order 3.");

        Assert.Equal(OrderReport.Failed("The arm is busy with the order 3."), await MoveAsync());
        _ = Assert.Single(_fake.Requests);
    }

    [Fact]
    public async Task A_failed_order_has_the_reason_of_the_arm()
    {
        _fake.Connections.Enqueue(
            [new MoveState { State = WireState.Failed, Failure = "The arm lost the part B1." }]);

        OrderReport last = await MoveAsync();

        Assert.Equal((OrderState.Failed, "The arm lost the part B1."), (last.State, last.Failure));
    }

    [Fact]
    public async Task The_arm_is_ready_when_it_answers() =>
        await Adapter.WaitUntilReadyAsync(Cancellation);

    [Fact]
    public async Task An_abort_ends_the_wait_for_the_order()
    {
        using CancellationTokenSource abort = new();
        _fake.Connections.Enqueue([new MoveState { State = WireState.Running }]);
        _fake.StaysOpen = true;

        Task<OrderReport> order = Adapter.MoveAsync(_order, _ => abort.Cancel(), abort.Token);

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => order);
    }

    private Task<OrderReport> MoveAsync() =>
        Adapter.MoveAsync(_order, _reports.Add, Cancellation);

    /// <summary>Each connection gets the next list of states.</summary>
    private sealed class FakeArm : Arm.ArmBase
    {
        public Queue<IReadOnlyList<MoveState>> Connections { get; } = [];

        public List<MovePartRequest> Requests { get; } = [];

        public Status? Refusal { get; set; }

        public bool StaysOpen { get; set; }

        public override async Task MovePart(
            MovePartRequest request,
            IServerStreamWriter<MoveState> responseStream,
            ServerCallContext context)
        {
            Requests.Add(request);
            if (Refusal is Status refusal)
            {
                throw new RpcException(refusal);
            }

            foreach (MoveState state in Connections.Dequeue())
            {
                await responseStream.WriteAsync(state, context.CancellationToken);
            }

            if (StaysOpen)
            {
                await Task.Delay(Timeout.Infinite, context.CancellationToken);
            }
        }

        public override Task<MoveState> GetMove(GetMoveRequest request, ServerCallContext context) =>
            throw new RpcException(new Status(StatusCode.NotFound, "The order 1 is unknown."));
    }
}
