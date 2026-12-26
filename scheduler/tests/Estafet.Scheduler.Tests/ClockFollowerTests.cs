using System.Net;
using System.Net.Sockets;
using Estafet.Api.Clock.V1;
using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Runs;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

/// <summary>The follower uses a real connection, because its errors are the interesting part.
/// </summary>
public sealed class ClockFollowerTests : IAsyncDisposable
{
    private readonly RunClock _clock = new();
    private readonly FakeTimeProvider _realTime = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly FakeClock _fake = new();
    private readonly DeviceConnections _connections;
    private readonly int _port = FindFreePort();
    private readonly Task<string> _following;
    private WebApplication? _server;

    public ClockFollowerTests()
    {
        _connections = new DeviceConnections(_realTime);
        _following = _connections
            .ConnectClock(new Uri($"http://127.0.0.1:{_port}"), _clock)
            .FollowAsync(_stop.Token);
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await ((Task)_following).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await StopServerAsync();
        _connections.Dispose();
        _stop.Dispose();
    }

    [Fact]
    public async Task The_scheduler_waits_when_the_world_starts_later()
    {
        await LetTimePassAsync(seconds: 40);
        Assert.False(_following.IsCompleted, "The follower ended before the world started.");

        await StartServerAsync();

        await WaitForTimeAsync(1);
    }

    [Fact]
    public async Task The_clock_continues_after_a_short_loss_of_the_connection()
    {
        await StartServerAsync();
        await WaitForTimeAsync(1);
        await StopServerAsync();
        await LetTimePassAsync(seconds: 20);
        _fake.Time = 25;
        await StartServerAsync();

        await WaitForTimeAsync(25);
    }

    [Fact]
    public async Task The_follower_ends_after_30_seconds_without_the_clock()
    {
        await StartServerAsync();
        await WaitForTimeAsync(1);
        await StopServerAsync();

        await AssertFollowerEndsAsync();
    }

    [Fact]
    public async Task The_follower_ends_when_the_world_stands_still_for_30_seconds()
    {
        // The server sends one time, and then the connection stays open without more times.
        await StartServerAsync();
        await WaitForTimeAsync(1);

        await AssertFollowerEndsAsync();
    }

    [Fact]
    public async Task The_follower_ends_when_the_world_comes_back_without_a_time()
    {
        await StartServerAsync();
        await WaitForTimeAsync(1);
        await StopServerAsync();
        _fake.Time = null;
        await StartServerAsync();

        await AssertFollowerEndsAsync();
    }

    private async Task AssertFollowerEndsAsync()
    {
        await LetTimePassAsync(seconds: 500);

        Assert.StartsWith(
            "No connection to the clock: ",
            await _following.WaitAsync(TimeSpan.FromSeconds(10), Cancellation),
            StringComparison.Ordinal);
    }

    private static int FindFreePort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task StartServerAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        _ = builder.Logging.ClearProviders();
        _ = builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(
            IPAddress.Loopback, _port, listen => listen.Protocols = HttpProtocols.Http2));
        _ = builder.Services.AddSingleton(_fake).AddGrpc();
        _server = builder.Build();
        _ = _server.MapGrpcService<FakeClock>();
        await _server.StartAsync(Cancellation);
    }

    private async Task StopServerAsync()
    {
        if (_server is not null)
        {
            _fake.Close();
            await _server.DisposeAsync();
            _server = null;
        }
    }

    private async Task WaitForTimeAsync(int seconds)
    {
        Task time = _clock.WaitUntilAsync(TimeSpan.FromSeconds(seconds), Cancellation);
        for (int second = 0; second < 20 && !time.IsCompleted; second++)
        {
            await LetTimePassAsync(seconds: 1);
            // A slow computer needs more real time for a connection.
            _ = await Task.WhenAny(time, Task.Delay(500, Cancellation));
        }

        await time.WaitAsync(TimeSpan.FromSeconds(1), Cancellation);
    }

    private async Task LetTimePassAsync(int seconds)
    {
        for (int second = 0; second < seconds && !_following.IsCompleted; second++)
        {
            _realTime.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(20, Cancellation);
        }
    }

    /// <summary>Sends one time to each new connection.</summary>
    private sealed class FakeClock : Clock.ClockBase
    {
        private TaskCompletionSource _end = new();

        public double? Time { get; set; } = 1;

        public void Close()
        {
            _end.SetResult();
            _end = new();
        }

        public override async Task Watch(
            WatchRequest request,
            IServerStreamWriter<WatchResponse> responseStream,
            ServerCallContext context)
        {
            if (Time is double time)
            {
                await responseStream.WriteAsync(
                    new WatchResponse { Time = time }, context.CancellationToken);
            }

            await _end.Task;
        }
    }
}
