using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace Estafet.Scheduler.Plugins.Testing;

/// <summary>The part of a test device that is the same for each API over HTTP, also for gRPC. The
/// connections are real ones on this computer, because their errors are an important part of the tests.
/// </summary>
public abstract class WebTestDevice : TestDevice
{
    private readonly Lock _lock = new();
    private readonly List<int> _orderNumbers = [];
    private CancellationTokenSource _connections = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _isAway;
    private bool _isSilent;
    private WebApplication? _server;

    /// <inheritdoc/>
    public override string Address => _server?.Urls.Single().TrimEnd('/')
        ?? throw new InvalidOperationException("Not started.");

    /// <inheritdoc/>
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

    /// <summary>The state that the order of the device has now.</summary>
    protected OrderState State { get; private set; } = OrderState.Accepted;

    /// <summary>Tells if the device must refuse each order.</summary>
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

    /// <summary>Starts the server on a free port. Call this one time, before the first test step.
    /// </summary>
    /// <param name="protocols">HTTP/2 for gRPC, and HTTP/1 for most of the other APIs.</param>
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
            CancellationToken closed;
            bool isSilent;
            lock (_lock)
            {
                closed = _connections.Token;
                isSilent = _isSilent;
            }

            // An abort before the start of the request is also possible.
            await using CancellationTokenRegistration onClosed = closed.Register(context.Abort);
            if (isSilent)
            {
                await Task.Delay(Timeout.Infinite, context.RequestAborted)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            else if (!closed.IsCancellationRequested)
            {
                await next(context);
            }
        });
        MapApi(_server);
        await _server.StartAsync(TestContext.Current.CancellationToken);
    }

    /// <inheritdoc/>
    public override void Show(OrderState state)
    {
        lock (_lock)
        {
            State = state;
            _changed.SetResult();
            _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <inheritdoc/>
    public override void RefuseOrders() => RefusesOrders = true;

    /// <inheritdoc/>
    public override void Disconnect()
    {
        lock (_lock)
        {
            _isAway = true;
            _connections.Cancel();
        }
    }

    /// <inheritdoc/>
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

    /// <inheritdoc/>
    public override void ReconnectWithoutAnswers()
    {
        lock (_lock)
        {
            _isSilent = true;
        }

        Reconnect();
    }

    /// <inheritdoc/>
    public override async ValueTask DisposeAsync()
    {
        Disconnect();
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }

        _connections.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Adds the services that the API needs, for example those of gRPC. Most APIs need none.
    /// </summary>
    /// <param name="builder">The server before its start.</param>
    protected virtual void AddServices(WebApplicationBuilder builder)
    {
        // Most APIs need no services.
    }

    /// <summary>Adds the paths of the API. They call <see cref="AddOrder"/> for each request to do an
    /// order, and answer with <see cref="State"/> and <see cref="RefusesOrders"/>.</summary>
    /// <param name="server">The server before its start.</param>
    protected abstract void MapApi(WebApplication server);

    /// <summary>Remembers the number of an order, also when the device refuses the order or already has
    /// it.</summary>
    /// <param name="number">The number in the request.</param>
    protected void AddOrder(int number)
    {
        lock (_lock)
        {
            _orderNumbers.Add(number);
        }
    }
}
