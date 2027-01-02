using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Tests;

/// <summary>A device that writes down its orders, and ends each one when the test permits it.
/// </summary>
internal sealed class FakeDevice(string name, IRunClock clock) : IArm, IMachine, IStorageRobot, IFleetManager
{
    /// <summary>Nobody waits when this is complete.</summary>
    private TaskCompletionSource? _permit;
    private int _ordersWithoutWait;

    public string Name => name;

    public List<object> Orders { get; } = [];

    /// <summary>The device answers when this is complete.</summary>
    public Task Ready { get; set; } = Task.CompletedTask;

    /// <summary>The device accepts no order before this is complete.</summary>
    public Task Accepts { get; set; } = Task.CompletedTask;

    /// <summary>The last report of each order.</summary>
    public OrderReport End { get; set; } = new(OrderState.Done);

    /// <summary>The numbers of all orders that the device did, also in the runs before.</summary>
    public HashSet<int> KnownNumbers { get; init; } = [];

    /// <summary>What the clock of the device shows when the clock of the run shows zero.</summary>
    public TimeSpan ClockStart { get; set; }

    /// <summary>This clock stands still while the device does an order, or null. An order that waits for
    /// <see cref="Permit"/> does not hold it.</summary>
    public IRunClock? RunClock { get; init; }

    /// <summary>The device continues to wait for its order when the scheduler does not wait any more.</summary>
    public bool IgnoresTheStop { get; set; }

    /// <summary>Sends one more report of the last order that the device accepted.</summary>
    public Action<OrderReport> Report { get; private set; } = _ => { };

    /// <summary>From now on, each order waits for <see cref="Permit"/>.</summary>
    /// <param name="after">This number of orders does not wait.</param>
    public void HoldOrders(int after = 0)
    {
        _ordersWithoutWait = after;
        _permit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public void Permit() => _permit?.SetResult();

    /// <summary>The vehicle of all transports.</summary>
    public string Vehicle { get; set; } = "vehicle-1";

    /// <summary>A plugin with an error does not say where the vehicle is.</summary>
    public bool DocksAreKnown { get; set; } = true;

    public bool IsClosed { get; private set; }

    public ValueTask DisposeAsync()
    {
        IsClosed = true;
        return ValueTask.CompletedTask;
    }

    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) =>
        Ready.WaitAsync(cancellationToken);

    public Task<OrderReport> MoveAsync(
        MoveOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        DoAsync(order.Number, order, onReport, cancellationToken);

    public Task<OrderReport> ProcessAsync(
        ProcessOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        DoAsync(order.Number, order, onReport, cancellationToken);

    public Task<OrderReport> StoreAsync(
        StorageOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        DoAsync(order.Number, $"store {order}", onReport, cancellationToken);

    public Task<OrderReport> RetrieveAsync(
        StorageOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        DoAsync(order.Number, $"retrieve {order}", onReport, cancellationToken);

    /// <summary>The fleet manager has one vehicle for each order number, so it is never busy.</summary>
    public Task<OrderReport> BringVehicleAsync(
        TransportOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        TransportAsync("bring", order, order.StartArea, onReport, cancellationToken);

    public Task<OrderReport> DriveAsync(
        TransportOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        TransportAsync("drive", order, order.EndArea, onReport, cancellationToken);

    public Task<OrderReport> ReleaseVehicleAsync(
        TransportOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        TransportAsync("release", order, order.EndArea, onReport, cancellationToken);

    private async Task<OrderReport> TransportAsync(
        string task,
        TransportOrder order,
        string area,
        Action<OrderReport> onReport,
        CancellationToken cancellationToken)
    {
        lock (Orders)
        {
            Orders.Add($"{task} {order}");
        }

        OrderReport running = new(
            OrderState.Running,
            AcceptedAt: ClockStart + clock.Now,
            ExpectedEnd: ClockStart + clock.Now + TimeSpan.FromSeconds(10),
            Vehicle: Vehicle,
            Place: DocksAreKnown ? $"{area}-dock-1" : null);
        return await FollowAsync(
            running, running with { ExpectedEnd = null }, onReport, cancellationToken);
    }

    private async Task<OrderReport> DoAsync(
        int number,
        object order,
        Action<OrderReport> onReport,
        CancellationToken cancellationToken)
    {
        lock (Orders)
        {
            if (!KnownNumbers.Add(number))
            {
                return End;
            }

            Orders.Add(order);
        }

        return await FollowAsync(
            new OrderReport(OrderState.Running, AcceptedAt: ClockStart + clock.Now),
            End,
            onReport,
            cancellationToken);
    }

    private async Task<OrderReport> FollowAsync(
        OrderReport running,
        OrderReport end,
        Action<OrderReport> onReport,
        CancellationToken cancellationToken)
    {
        cancellationToken = IgnoresTheStop ? CancellationToken.None : cancellationToken;
        await Accepts.WaitAsync(cancellationToken);
        TimeSpan start = clock.Now;
        Report = onReport;
        Task permit = Orders.Count > _ordersWithoutWait && _permit is not null
            ? _permit.Task
            : Task.CompletedTask;
        // The scheduler releases the clock after the first report, so the device must hold it before.
        using IClockHold? work = permit.IsCompleted ? RunClock?.Hold() : null;
        onReport(running);
        await permit.WaitAsync(cancellationToken);

        using IClockHold hold = clock.Hold();
        await hold.WaitUntilAsync(start + TimeSpan.FromSeconds(10), cancellationToken);
        OrderReport last = end with
        {
            State = End.State,
            Failure = End.Failure,
            Result = End.Result,
            AcceptedAt = ClockStart + start,
            EndedAt = ClockStart + clock.Now,
        };
        onReport(last);
        return last;
    }
}

/// <summary>Keeps all events of a run, and lets a test wait for one.</summary>
internal sealed class EventRecorder : IRunObserver
{
    private readonly Lock _lock = new();
    private readonly List<RunEvent> _events = [];
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IReadOnlyList<RunEvent> Events
    {
        get
        {
            lock (_lock)
            {
                return [.. _events];
            }
        }
    }

    public void Observe(RunEvent runEvent)
    {
        lock (_lock)
        {
            _events.Add(runEvent);
            _changed.SetResult();
            _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>Waits until an event of this type exists, and returns the first one.</summary>
    /// <param name="condition">If given, the event must also obey this.</param>
    public async Task<T> WaitForAsync<T>(Func<T, bool>? condition = null)
        where T : RunEvent
    {
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                if (_events.OfType<T>().FirstOrDefault(condition ?? (_ => true)) is T found)
                {
                    return found;
                }

                changed = _changed.Task;
            }

            await changed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
    }
}
