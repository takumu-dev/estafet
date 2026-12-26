using Estafet.Api.Clock.V1;
using Estafet.Scheduler.GrpcConnections;
using Estafet.Scheduler.Plugins;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Configuration;

namespace Estafet.Scheduler.Clocks.Simulated;

/// <summary>Shows the time of the world program, which simulates the factory.</summary>
public sealed class SimulatedClock : IRunningClock
{
    private const string _addressSetting = "ClockAddress";
    private const string _standardAddress = "http://world-clock:50052";
    private static readonly TimeSpan _pause = TimeSpan.FromSeconds(1);
    private readonly RunClock _clock = new();
    private readonly Uri _address;
    private readonly TimeProvider _realTime;

    internal SimulatedClock(Uri address, TimeProvider realTime)
    {
        _address = address;
        _realTime = realTime;
    }

    /// <summary>The setting <c>ClockAddress</c> says where the world program is.</summary>
    public static ClockOption Option { get; } = new("simulated", Open);

    /// <inheritdoc/>
    public TimeSpan Now => _clock.Now;

    /// <summary>The world program sends its time to all device programs.</summary>
    public bool DevicesUseIt => true;

    /// <inheritdoc/>
    public Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken) =>
        _clock.WaitUntilAsync(time, cancellationToken);

    /// <summary>
    /// Follows the clock of the world, and connects again when the connection stops. Returns the
    /// reason when no time came for too long, also when the connection is open but the world stands
    /// still. It waits without a limit for the first time, because the 3D world needs time to start.
    /// </summary>
    /// <param name="cancellationToken">Ends the connection.</param>
    public async Task<string> RunAsync(CancellationToken cancellationToken)
    {
        using GrpcChannel channel = GrpcConnection.Open(_address);
        Clock.ClockClient client = new(channel);
        long lastTimeAt = _realTime.GetTimestamp();
        while (true)
        {
            string reason = "The clock closed the connection.";
            using CancellationTokenSource silence = new(ConnectionKeeper.Limit, _realTime);
            using var either =
                CancellationTokenSource.CreateLinkedTokenSource(silence.Token, cancellationToken);
            try
            {
                using AsyncServerStreamingCall<WatchResponse> call =
                    client.Watch(new WatchRequest(), cancellationToken: either.Token);
                await foreach (
                    WatchResponse response in call.ResponseStream.ReadAllAsync(either.Token))
                {
                    lastTimeAt = _realTime.GetTimestamp();
                    silence.CancelAfter(ConnectionKeeper.Limit);
                    _clock.AdvanceTo(TimeSpan.FromSeconds(response.Time));
                }
            }
            catch (Exception error) when (GrpcConnection.IsProblem(error, cancellationToken))
            {
                reason = GrpcConnection.ReasonOf(error);
            }

            if (_clock.Now > TimeSpan.Zero
                && _realTime.GetElapsedTime(lastTimeAt) >= ConnectionKeeper.Limit)
            {
                return $"No connection to the clock of the simulated world: {reason}";
            }

            await Task.Delay(_pause, _realTime, cancellationToken);
        }
    }

    private static Checked<IRunningClock> Open(IConfiguration settings, TimeProvider realTime) =>
        WebAddress.Read(settings[_addressSetting] ?? _standardAddress) switch
        {
            Checked<Uri>.Valid(Uri address) =>
                new Checked<IRunningClock>.Valid(new SimulatedClock(address, realTime)),
            Checked<Uri>.NotValid(string reason) =>
                new Checked<IRunningClock>.NotValid($"{_addressSetting}: {reason}"),
            _ => throw new InvalidOperationException("The result of the check is unknown."),
        };
}
