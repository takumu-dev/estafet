using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Estafet.Api.Clock.V1;
using Estafet.Scheduler.Plugins;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Clocks.Simulated.Tests;

/// <summary>The clock uses a real connection, because its errors are the interesting part.</summary>
public sealed class SimulatedClockTests : IAsyncDisposable
{
    private readonly FakeTimeProvider _realTime = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly FakeClock _fake = new();
    private readonly SimulatedClock _clock;
    private readonly int _port = FindFreePort();
    private readonly Task<string> _running;
    private WebApplication? _server;

    public SimulatedClockTests()
    {
        _clock = new SimulatedClock(new Uri($"http://127.0.0.1:{_port}"), _realTime);
        _running = _clock.RunAsync(_stop.Token);
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await ((Task)_running).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await StopServerAsync();
        _stop.Dispose();
    }

    [Fact]
    public async Task The_scheduler_waits_when_the_world_starts_later()
    {
        await LetTimePassAsync(seconds: 40);
        Assert.False(_running.IsCompleted, "The clock ended before the world started.");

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
    public async Task The_clock_ends_after_30_seconds_without_the_world()
    {
        await StartServerAsync();
        await WaitForTimeAsync(1);
        await StopServerAsync();

        await AssertClockEndsAsync();
    }

    [Fact]
    public async Task The_clock_ends_when_the_world_stands_still_for_30_seconds()
    {
        // The server sends one time, and then the connection stays open without more times.
        await StartServerAsync();
        await WaitForTimeAsync(1);

        await AssertClockEndsAsync();
    }

    [Fact]
    public async Task The_clock_ends_when_the_world_comes_back_without_a_time()
    {
        await StartServerAsync();
        await WaitForTimeAsync(1);
        await StopServerAsync();
        _fake.Time = null;
        await StartServerAsync();

        await AssertClockEndsAsync();
    }

    /// <summary>A plan for a large factory can need more real time than the limit for a silent clock.
    /// </summary>
    [Fact]
    public async Task The_scheduler_confirms_a_time_after_its_work_also_when_this_needs_a_long_time()
    {
        _fake.SentReports = new OrderReports { Order = 7, Count = 1 };
        IClockHold work = _clock.Hold();
        await StartServerAsync();
        await WaitForTimeAsync(1);
        FollowRequest join = await _fake.Requests.Reader.ReadAsync(Cancellation);
        Assert.Equal("scheduler", join.Join.Program);
        _clock.CountReport(7);

        await LetTimePassAsync(seconds: 100);
        Assert.False(_running.IsCompleted, "The clock ended during the work of the scheduler.");
        Assert.False(_fake.Requests.Reader.TryRead(out _), "The confirmation is too early.");
        work.Dispose();

        FollowRequest answer = await _fake.Requests.Reader.ReadAsync(Cancellation);
        Assert.True(answer.Confirmation.Worked);
    }

    /// <summary>The scheduler uses real time limits only when the world does not wait for it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_clock_says_if_the_world_waits_for_the_scheduler(bool mustConfirm)
    {
        _fake.SentReports = mustConfirm ? new OrderReports { Order = 7, Count = 0 } : null;
        await StartServerAsync();
        await WaitForFirstTimeAsync();

        Assert.Equal(mustConfirm, _clock.StandsStillForWork);
    }

    /// <summary>A report and a time use different connections, so the time can be faster.</summary>
    [Fact]
    public async Task The_scheduler_confirms_a_time_after_all_reports_for_it_arrived()
    {
        _fake.SentReports = new OrderReports { Order = 7, Count = 2 };
        await StartServerAsync();
        await WaitForFirstTimeAsync();

        _ = await _fake.Requests.Reader.ReadAsync(Cancellation);
        _clock.CountReport(7);
        await Task.Delay(100, Cancellation);
        Assert.False(_fake.Requests.Reader.TryRead(out _), "The confirmation is too early.");
        _clock.CountReport(7);

        FollowRequest answer = await _fake.Requests.Reader.ReadAsync(Cancellation);
        Assert.False(answer.Confirmation.Worked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_scheduler_confirms_its_work_again_after_a_lost_connection(bool isSudden)
    {
        _fake.SentReports = new OrderReports { Order = 7, Count = 0 };
        IClockHold work = _clock.Hold();
        await StartServerAsync();
        await WaitForFirstTimeAsync();

        _ = await _fake.Requests.Reader.ReadAsync(Cancellation);
        // The connection ends during the work.
        if (isSudden)
        {
            _fake.Abort();
        }

        _fake.Close();
        await Task.Delay(100, Cancellation);
        work.Dispose();
        while (!_fake.Requests.Reader.TryPeek(out _) && !_running.IsCompleted)
        {
            await LetTimePassAsync(seconds: 1);
        }

        Assert.False(_running.IsCompleted, "The clock ended after a short problem.");
        FollowRequest join = await _fake.Requests.Reader.ReadAsync(Cancellation);
        Assert.NotNull(join.Join);
        FollowRequest answer = await _fake.Requests.Reader.ReadAsync(Cancellation);
        Assert.True(answer.Confirmation.Worked);
    }

    [Fact]
    public async Task The_scheduler_reports_its_work_only_one_time()
    {
        _fake.SentReports = new OrderReports { Order = 7, Count = 0 };
        _fake.LaterTime = 2;
        using (_clock.Hold())
        {
            // This work is complete before the first time.
        }

        await StartServerAsync();
        await WaitForFirstTimeAsync();

        _ = await _fake.Requests.Reader.ReadAsync(Cancellation);
        FollowRequest first = await _fake.Requests.Reader.ReadAsync(Cancellation);
        FollowRequest second = await _fake.Requests.Reader.ReadAsync(Cancellation);
        Assert.Equal((true, false), (first.Confirmation.Worked, second.Confirmation.Worked));
    }

    private async Task AssertClockEndsAsync()
    {
        await LetTimePassAsync(seconds: 500);

        Assert.StartsWith(
            "No connection to the clock of the simulated world: ",
            await _running.WaitAsync(TimeSpan.FromSeconds(10), Cancellation),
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
        using IClockHold hold = _clock.Hold();
        Task time = hold.WaitUntilAsync(TimeSpan.FromSeconds(seconds), Cancellation);
        for (int second = 0; second < 20 && !time.IsCompleted; second++)
        {
            await LetTimePassAsync(seconds: 1);
            // A slow computer needs more real time for a connection.
            _ = await Task.WhenAny(time, Task.Delay(500, Cancellation));
        }

        await time.WaitAsync(TimeSpan.FromSeconds(1), Cancellation);
    }

    /// <summary>Waits without work for the scheduler. The clock connects again after 1 second. From then
    /// on, no time passes, because a slow computer would lose the connection.</summary>
    private async Task WaitForFirstTimeAsync()
    {
        while (_clock.Now == TimeSpan.Zero && !_running.IsCompleted)
        {
            if (!_fake.Requests.Reader.TryPeek(out _))
            {
                _realTime.Advance(TimeSpan.FromSeconds(1));
                _ = await Task.WhenAny(
                    _fake.Requests.Reader.WaitToReadAsync(Cancellation).AsTask(),
                    Task.Delay(500, Cancellation));
            }

            await Task.Delay(20, Cancellation);
        }
    }

    private async Task LetTimePassAsync(int seconds)
    {
        for (int second = 0; second < seconds && !_running.IsCompleted; second++)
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

        /// <summary>The time after the first confirmation.</summary>
        public double? LaterTime { get; set; }

        public void Close()
        {
            _end.SetResult();
            _end = new();
        }

        /// <summary>The scheduler must confirm the time. The answer goes to
        /// <see cref="Requests"/>.</summary>
        public OrderReports? SentReports { get; set; }

        /// <summary>Cuts the connection, as a program that stops suddenly does.</summary>
        public Action Abort { get; private set; } = () => { };

        public Channel<FollowRequest> Requests { get; } =
            Channel.CreateUnbounded<FollowRequest>();

        public override async Task Follow(
            IAsyncStreamReader<FollowRequest> requestStream,
            IServerStreamWriter<FollowResponse> responseStream,
            ServerCallContext context)
        {
            Task end = _end.Task;
            Abort = context.GetHttpContext().Abort;
            _ = await requestStream.MoveNext(context.CancellationToken);
            await Requests.Writer.WriteAsync(requestStream.Current, context.CancellationToken);
            if (Time is double time)
            {
                FollowResponse response = new() { Time = time, MustConfirm = SentReports is not null };
                if (SentReports is not null)
                {
                    response.Reports.Add(SentReports);
                }

                await responseStream.WriteAsync(response, context.CancellationToken);
            }

            if (SentReports is not null
                && await ReadAnswerAsync(requestStream, end, context.CancellationToken)
                && LaterTime is double later)
            {
                await responseStream.WriteAsync(
                    new FollowResponse { Time = later, MustConfirm = true }, context.CancellationToken);
                _ = await ReadAnswerAsync(requestStream, end, context.CancellationToken);
            }

            await end;
        }

        private async Task<bool> ReadAnswerAsync(
            IAsyncStreamReader<FollowRequest> requests, Task end, CancellationToken cancellationToken)
        {
            Task<bool> answer = requests.MoveNext(cancellationToken);
            if (await Task.WhenAny(answer, end) != answer || !await answer)
            {
                return false;
            }

            await Requests.Writer.WriteAsync(requests.Current, cancellationToken);
            return true;
        }
    }
}
