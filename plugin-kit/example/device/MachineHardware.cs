using Estafet.Scheduler.GrpcConnections;
using Estafet.World.V1;
using Grpc.Core;
using Grpc.Net.Client;

namespace Acme.Device;

/// <summary>What the scenario file plans for one step of a part.</summary>
/// <param name="ExtraTime">How much longer than its program the step takes.</param>
/// <param name="IsGood">The inspection finds that the part is good.</param>
internal sealed record PlannedStep(TimeSpan ExtraTime, bool IsGood);

/// <summary>The simulated hardware of the machine: the place for a part, and the signal light.</summary>
/// <param name="machine">The name of the machine in the factory file.</param>
/// <param name="address">The address of the world program, which has the hardware.</param>
internal sealed class MachineHardware(string machine, Uri address) : IDisposable
{
    // The light becomes red after 5 seconds without a state.
    private static readonly TimeSpan _pause = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan _answerLimit = TimeSpan.FromSeconds(10);
    private readonly GrpcChannel _channel = GrpcConnection.Open(address);

    public void Dispose() => _channel.Dispose();

    /// <summary>Starts to work on the part in the machine. Returns null when there is no part.
    /// </summary>
    public async Task<PlannedStep?> StartAsync(int order, CancellationToken cancellationToken)
    {
        StartProcessRequest request = new() { Machine = machine, Order = order };
        try
        {
            StartProcessResponse step = await new WorldLink.WorldLinkClient(_channel)
                .StartProcessAsync(
                    request,
                    deadline: DateTime.UtcNow + _answerLimit,
                    cancellationToken: cancellationToken);
            return new PlannedStep(TimeSpan.FromSeconds(step.ExtraSeconds), !step.Rejected);
        }
        catch (RpcException error) when (error.StatusCode is StatusCode.FailedPrecondition)
        {
            return null;
        }
    }

    /// <summary>Returns how much longer the work takes now. It is zero when the work can end.</summary>
    public async Task<TimeSpan> ReadDelayAsync(CancellationToken cancellationToken)
    {
        GetDelayResponse delay = await new WorldLink.WorldLinkClient(_channel).GetDelayAsync(
            new GetDelayRequest { Device = machine },
            deadline: DateTime.UtcNow + _answerLimit,
            cancellationToken: cancellationToken);
        return TimeSpan.FromSeconds(delay.Seconds);
    }

    /// <summary>Shows on the signal light if the machine works, until the connection stops.</summary>
    public async Task ShowStateAsync(Func<bool> isBusy, CancellationToken cancellationToken)
    {
        using AsyncClientStreamingCall<ShowMachineStateRequest, ShowMachineStateResponse> call =
            new WorldLink.WorldLinkClient(_channel)
                .ShowMachineState(cancellationToken: cancellationToken);
        while (true)
        {
            ShowMachineStateRequest state = new()
            {
                Machine = machine,
                State = isBusy() ? MachineState.Works : MachineState.Waits,
            };
            await call.RequestStream.WriteAsync(state, cancellationToken);
            await Task.Delay(_pause, cancellationToken);
        }
    }
}
