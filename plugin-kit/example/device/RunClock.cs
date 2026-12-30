using Estafet.Api.Clock.V1;
using Estafet.Scheduler.GrpcConnections;
using Grpc.Core;
using Grpc.Net.Client;

namespace Acme.Device;

/// <summary>
/// Follows the clock of the run. Each simulated device must do this: the clock of a fast run stands
/// still until all devices confirmed the present time.
/// </summary>
/// <param name="device">The name of the device in the factory file.</param>
/// <param name="address">The address of the clock.</param>
internal sealed partial class RunClock(string device, Uri address, ILogger<RunClock> logger)
    : BackgroundService
{
    private static readonly TimeSpan _pause = TimeSpan.FromSeconds(1);
    private long _now;
    private bool _isReady;

    /// <summary>The time of the run.</summary>
    public TimeSpan Now => TimeSpan.FromTicks(Volatile.Read(ref _now));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using GrpcChannel channel = GrpcConnection.Open(address);
        Clock.ClockClient client = new(channel);
        while (true)
        {
            try
            {
                await FollowAsync(client, stoppingToken);
            }
            catch (Exception error) when (GrpcConnection.IsProblem(error, stoppingToken))
            {
                LogNoConnection(GrpcConnection.ReasonOf(error));
            }

            await Task.Delay(_pause, stoppingToken);
        }
    }

    private async Task FollowAsync(Clock.ClockClient client, CancellationToken cancellationToken)
    {
        using AsyncDuplexStreamingCall<FollowRequest, FollowResponse> call =
            client.Follow(cancellationToken: cancellationToken);
        FollowRequest join = new() { Join = new Join { Program = device } };
        await call.RequestStream.WriteAsync(join, cancellationToken);
        await foreach (FollowResponse time in call.ResponseStream.ReadAllAsync(cancellationToken))
        {
            Volatile.Write(ref _now, TimeSpan.FromSeconds(time.Time).Ticks);
            if (!_isReady)
            {
                // An order needs the time. Docker looks for this file, and then the run can start.
                await File.WriteAllTextAsync("/tmp/ready", "", cancellationToken);
                _isReady = true;
            }

            if (time.MustConfirm)
            {
                // This device has no work of its own. Its answers depend only on the time and on the
                // questions of the scheduler. So it can confirm the time immediately.
                FollowRequest confirmation = new() { Confirmation = new Confirmation() };
                await call.RequestStream.WriteAsync(confirmation, cancellationToken);
            }
        }
    }

    [LoggerMessage(LogLevel.Warning, "No connection to the clock: {Reason}")]
    private partial void LogNoConnection(string reason);
}
