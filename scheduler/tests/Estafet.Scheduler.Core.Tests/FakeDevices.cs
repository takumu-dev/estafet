using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Tests;

/// <summary>A device that writes down its orders, and ends each one when the test permits it.
/// </summary>
internal sealed class FakeDevice(string name, IRunClock clock) : IArm, IMachine
{
    /// <summary>Nobody waits when this is complete.</summary>
    private TaskCompletionSource? _permit;

    public string Name => name;

    public List<object> Orders { get; } = [];

    /// <summary>The device answers when this is complete.</summary>
    public Task Ready { get; set; } = Task.CompletedTask;

    /// <summary>The last report of each order.</summary>
    public OrderReport End { get; set; } = new(OrderState.Done);

    /// <summary>The numbers of all orders that the device did, also in the runs before.</summary>
    public HashSet<int> KnownNumbers { get; init; } = [];

    /// <summary>What the clock of the device shows when the clock of the run shows zero.</summary>
    public TimeSpan ClockStart { get; set; }

    /// <summary>From now on, each order waits for <see cref="Permit"/>.</summary>
    public void HoldOrders() =>
        _permit = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Permit() => _permit?.SetResult();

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

        TimeSpan start = clock.Now;
        onReport(new OrderReport(OrderState.Running, AcceptedAt: ClockStart + start));
        if (_permit is not null)
        {
            await _permit.Task.WaitAsync(cancellationToken);
        }

        using IClockHold hold = clock.Hold();
        await hold.WaitUntilAsync(start + TimeSpan.FromSeconds(10), cancellationToken);
        OrderReport last = End with
        {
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
    public async Task<T> WaitForAsync<T>()
        where T : RunEvent
    {
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                if (_events.OfType<T>().FirstOrDefault() is T found)
                {
                    return found;
                }

                changed = _changed.Task;
            }

            await changed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
    }
}
