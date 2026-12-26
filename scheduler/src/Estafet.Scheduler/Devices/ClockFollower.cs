using Estafet.Api.Clock.V1;
using Estafet.Scheduler.Runs;
using Grpc.Core;

namespace Estafet.Scheduler.Devices;

/// <summary>Moves the clock of the scheduler with the clock of the world program.</summary>
internal sealed class ClockFollower(
    Estafet.Api.Clock.V1.Clock.ClockClient client, RunClock clock, TimeProvider realTime)
{
    private static readonly TimeSpan _pause = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Follows the clock, and connects again when the connection stops. Returns the reason when no
    /// time came for too long, also when the connection is open but the world stands still. It waits
    /// without a limit for the first time, because the 3D world needs time to start.
    /// </summary>
    public async Task<string> FollowAsync(CancellationToken cancellationToken)
    {
        long lastTimeAt = realTime.GetTimestamp();
        while (true)
        {
            string reason = "The clock closed the connection.";
            using CancellationTokenSource silence = new(ConnectionKeeper.Limit, realTime);
            using var either =
                CancellationTokenSource.CreateLinkedTokenSource(silence.Token, cancellationToken);
            try
            {
                using AsyncServerStreamingCall<WatchResponse> call =
                    client.Watch(new WatchRequest(), cancellationToken: either.Token);
                await foreach (
                    WatchResponse response in call.ResponseStream.ReadAllAsync(either.Token))
                {
                    lastTimeAt = realTime.GetTimestamp();
                    silence.CancelAfter(ConnectionKeeper.Limit);
                    clock.AdvanceTo(TimeSpan.FromSeconds(response.Time));
                }
            }
            catch (Exception error) when (GrpcConnection.IsProblem(error, cancellationToken))
            {
                reason = GrpcConnection.ReasonOf(error);
            }

            if (clock.Now > TimeSpan.Zero
                && realTime.GetElapsedTime(lastTimeAt) >= ConnectionKeeper.Limit)
            {
                return $"No connection to the clock: {reason}";
            }

            await Task.Delay(_pause, realTime, cancellationToken);
        }
    }
}
