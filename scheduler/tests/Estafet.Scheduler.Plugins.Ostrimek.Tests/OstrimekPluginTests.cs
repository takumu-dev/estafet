using Estafet.Api.Arm.V1;
using Estafet.Scheduler.Plugins.Testing;
using Estafet.Scheduler.Plugins.Tests;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using OrderState = Estafet.Scheduler.Plugins.OrderState;
using WireState = Estafet.Api.Arm.V1.OrderState;

namespace Estafet.Scheduler.Plugins.Ostrimek.Tests;

/// <summary>The gRPC arm obeys the standard rules for all plugins.</summary>
public sealed class OstrimekPluginTests : ArmPluginRules<OstrimekPlugin>
{
    protected override async Task<TestDevice> StartDeviceAsync()
    {
        TestArm arm = new();
        // Without encryption, gRPC needs a port that speaks only HTTP/2.
        await arm.StartAsync(HttpProtocols.Http2);
        return arm;
    }

    private sealed class TestArm : WebTestDevice
    {
        protected override void AddServices(WebApplicationBuilder builder) =>
            builder.Services.AddSingleton(new Service(this)).AddGrpc();

        protected override void MapApi(WebApplication server) =>
            server.MapGrpcService<Service>();

        private sealed class Service(TestArm arm) : Arm.ArmBase
        {
            public override async Task MovePart(
                MovePartRequest request,
                IServerStreamWriter<MoveState> responseStream,
                ServerCallContext context)
            {
                arm.AddOrder(request.Order);
                if (arm.RefusesOrders)
                {
                    throw new RpcException(
                        new Status(StatusCode.FailedPrecondition, "The arm is busy."));
                }

                while (true)
                {
                    Task changed = arm.Changed;
                    OrderState state = arm.State;
                    await responseStream.WriteAsync(Translate(state), context.CancellationToken);
                    if (state is OrderState.Done or OrderState.Failed)
                    {
                        return;
                    }

                    await changed.WaitAsync(context.CancellationToken);
                }
            }

            public override Task<MoveState> GetMove(
                GetMoveRequest request, ServerCallContext context) =>
                throw new RpcException(new Status(StatusCode.NotFound, "The order is unknown."));

            private static MoveState Translate(OrderState state) => state switch
            {
                OrderState.Accepted => new MoveState { State = WireState.Accepted },
                OrderState.Running => new MoveState { State = WireState.Running },
                OrderState.Done => new MoveState { State = WireState.Done },
                _ => new MoveState
                {
                    State = WireState.Failed,
                    Failure = "The arm lost the part.",
                },
            };
        }
    }
}
