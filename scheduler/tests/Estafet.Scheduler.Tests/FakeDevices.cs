using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

/// <summary>A clock that jumps to each time that somebody waits for.</summary>
internal sealed class JumpingClock : IRunClock
{
    private readonly RunClock _clock = new();

    public TimeSpan Now => _clock.Now;

    public Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _clock.AdvanceTo(time);
        return Task.CompletedTask;
    }
}

/// <summary>A device that writes down its orders, and ends each one when the test permits it.
/// </summary>
internal sealed class FakeDevice(string name, IRunClock clock) : IArm, IMachine
{
    /// <summary>Nobody waits when this is complete.</summary>
    private TaskCompletionSource? _permit;

    public string Name => name;

    public List<object> Orders { get; } = [];

    /// <summary>The last report of each order.</summary>
    public OrderReport End { get; set; } = new(OrderState.Done);

    /// <summary>From now on, each order waits for <see cref="Permit"/>.</summary>
    public void HoldOrders() =>
        _permit = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Permit() => _permit?.SetResult();

    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<OrderReport> MoveAsync(
        MoveOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        DoAsync(order, onReport, cancellationToken);

    public Task<OrderReport> ProcessAsync(
        ProcessOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        DoAsync(order, onReport, cancellationToken);

    private async Task<OrderReport> DoAsync(
        object order, Action<OrderReport> onReport, CancellationToken cancellationToken)
    {
        lock (Orders)
        {
            Orders.Add(order);
        }

        TimeSpan start = clock.Now;
        onReport(new OrderReport(OrderState.Running, AcceptedAt: start));
        if (_permit is not null)
        {
            await _permit.Task.WaitAsync(cancellationToken);
        }

        await clock.WaitUntilAsync(start + TimeSpan.FromSeconds(10), cancellationToken);
        OrderReport last = End with { AcceptedAt = start, EndedAt = clock.Now };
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
