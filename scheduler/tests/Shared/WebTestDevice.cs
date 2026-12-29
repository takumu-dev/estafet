using System.Net;
using Estafet.Scheduler.Plugins.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace Estafet.Scheduler.Plugins.Tests;

/// <summary>The part of a test device that is the same for each API over HTTP. The connections are
/// real ones on this computer, because their errors are an important part of the tests.</summary>
internal abstract class WebTestDevice : TestDevice
{
    private readonly Lock _lock = new();
    private readonly List<int> _orderNumbers = [];
    private CancellationTokenSource _connections = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _isAway;
    private bool _isSilent;
    private WebApplication? _server;

    public override string Address => _server?.Urls.Single().TrimEnd('/')
        ?? throw new InvalidOperationException("Not started.");

    public override IReadOnlyList<int> OrderNumbers
    {
        get
        {
            lock (_lock)
            {
                return [.. _orderNumbers];
            }
        }
    }

    protected OrderState State { get; private set; } = OrderState.Accepted;

    protected bool RefusesOrders { get; private set; }

    /// <summary>Ends with the next change of the state.</summary>
    protected Task Changed
    {
        get
        {
            lock (_lock)
            {
                return _changed.Task;
            }
        }
    }

    public async Task StartAsync(HttpProtocols protocols)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        _ = builder.Logging.ClearProviders();
        _ = builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(
            IPAddress.Loopback, 0, listen => listen.Protocols = protocols));
        AddServices(builder);
        _server = builder.Build();
        _ = _server.Use(async (context, next) =>
        {
            CancellationToken cut;
            bool isSilent;
            lock (_lock)
            {
                cut = _connections.Token;
                isSilent = _isSilent;
            }

            // An abort before the start of the request is also possible.
            await using CancellationTokenRegistration onCut = cut.Register(context.Abort);
            if (isSilent)
            {
                await Task.Delay(Timeout.Infinite, context.RequestAborted)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            else if (!cut.IsCancellationRequested)
            {
                await next(context);
            }
        });
        MapApi(_server);
        await _server.StartAsync(TestContext.Current.CancellationToken);
    }

    public override void Show(OrderState state)
    {
        lock (_lock)
        {
            State = state;
            _changed.SetResult();
            _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public override void RefuseOrders() => RefusesOrders = true;

    public override void Disconnect()
    {
        lock (_lock)
        {
            _isAway = true;
            _connections.Cancel();
        }
    }

    public override void Reconnect()
    {
        lock (_lock)
        {
            if (_isAway)
            {
                _isAway = false;
                _connections.Dispose();
                _connections = new();
            }
        }
    }

    public override void ReconnectWithoutAnswers()
    {
        lock (_lock)
        {
            _isSilent = true;
        }

        Reconnect();
    }

    public override async ValueTask DisposeAsync()
    {
        Disconnect();
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }

        _connections.Dispose();
    }

    protected abstract void AddServices(WebApplicationBuilder builder);

    protected abstract void MapApi(WebApplication server);

    protected void AddOrder(int number)
    {
        lock (_lock)
        {
            _orderNumbers.Add(number);
        }
    }
}
