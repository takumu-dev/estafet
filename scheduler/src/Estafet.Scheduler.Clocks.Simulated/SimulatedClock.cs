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
    private const string _program = "scheduler";
    private const string _addressSetting = "ClockAddress";
    private const string _standardAddress = "http://world-clock:50052";
    private static readonly TimeSpan _pause = TimeSpan.FromSeconds(1);
    private readonly RunClock _clock;
    private readonly Uri _address;
    private readonly TimeProvider _realTime;

    internal SimulatedClock(Uri address, TimeProvider realTime)
    {
        _address = address;
        _realTime = realTime;
        _clock = new RunClock(realTime);
    }

    /// <summary>The setting <c>ClockAddress</c> says where the world program is.</summary>
    public static ClockOption Option { get; } = new("simulated", Open);

    /// <inheritdoc/>
    public TimeSpan Now => _clock.Now;

    /// <summary>The world program sends its time to all device programs.</summary>
    public bool DevicesUseIt => true;

    /// <summary>The calculated world waits for the work, and the 3D world does not.</summary>
    public bool StandsStillForWork { get; private set; }

    /// <inheritdoc/>
    public IClockHold Hold() => _clock.Hold();

    /// <inheritdoc/>
    public void CountReport(int order) => _clock.CountReport(order);

    /// <summary>
    /// Follows the clock of the world, and connects again when the connection stops. Returns the
    /// reason when no time came for too long, also when the connection is open but the world stands
    /// still. It waits without a limit for the first time, because the 3D world needs time to start.
    /// The clock of the calculated world goes on only after the scheduler confirms each time.
    /// </summary>
    /// <param name="cancellationToken">Ends the connection.</param>
    public async Task<string> RunAsync(CancellationToken cancellationToken)
    {
        using GrpcChannel channel = GrpcConnection.Open(_address);
        Clock.ClockClient client = new(channel);
        long lastTimeAt = _realTime.GetTimestamp();
        // After a lost connection, the world asks for the same time again.
        bool worked = false;
        while (true)
        {
            string reason = "The clock closed the connection.";
            bool isConfirmed = false;
            using CancellationTokenSource silence = new(ConnectionKeeper.Limit, _realTime);
            using var either =
                CancellationTokenSource.CreateLinkedTokenSource(silence.Token, cancellationToken);
            try
            {
                using AsyncDuplexStreamingCall<FollowRequest, FollowResponse> call =
                    client.Follow(cancellationToken: either.Token);
                await call.RequestStream.WriteAsync(
                    new FollowRequest { Join = new Join { Program = _program } }, either.Token);
                await foreach (
                    FollowResponse response in call.ResponseStream.ReadAllAsync(either.Token))
                {
                    // When the world continues, it has the confirmation.
                    worked &= !isConfirmed;
                    StandsStillForWork = response.MustConfirm;
                    _clock.AdvanceTo(TimeSpan.FromSeconds(response.Time));
                    if (response.MustConfirm)
                    {
                        // Now the world waits for the scheduler, for example for a new plan.
                        silence.CancelAfter(Timeout.InfiniteTimeSpan);
                        worked |= await WaitUntilIdleAsync(response.Reports, either.Token);
                        FollowRequest answer = new()
                        {
                            Confirmation = new Confirmation { Worked = worked },
                        };
                        await call.RequestStream.WriteAsync(answer, either.Token);
                        isConfirmed = true;
                    }

                    lastTimeAt = _realTime.GetTimestamp();
                    silence.CancelAfter(ConnectionKeeper.Limit);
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

    /// <summary>Waits until all work for the present time is complete. Returns true if there was
    /// work.</summary>
    private Task<bool> WaitUntilIdleAsync(
        IEnumerable<OrderReports> reports, CancellationToken cancellationToken) =>
        _clock.WaitUntilIdleAsync(
            [.. reports.Select(sent => KeyValuePair.Create(sent.Order, sent.Count))],
            cancellationToken);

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
