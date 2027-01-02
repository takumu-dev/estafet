using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Plugins.Tests;

public sealed class ConnectionKeeperTests
{
    private static readonly OrderReport _running = new(OrderState.Running, TimeSpan.Zero);
    private static readonly OrderReport _done = new(OrderState.Done, TimeSpan.Zero);
    private readonly FakeTimeProvider _realTime = new() { AutoAdvanceAmount = TimeSpan.Zero };
    private readonly List<OrderReport> _reports = [];
    private int _connections;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_order_continues_after_a_lost_connection()
    {
        Task<OrderReport> order = Follow((number, receive) =>
        {
            receive(_running);
            return number < 3 ? new ConnectionEnd.Lost("away") : new ConnectionEnd.Ended(_done);
        });
        LetTimePass(order, TimeSpan.FromSeconds(5));

        Assert.Equal(_done, await order);
        Assert.Equal(3, _connections);
        // The second and the third connection repeat the state "running".
        Assert.Equal([_running, _done], _reports);
    }

    [Fact]
    public async Task An_order_is_failed_after_30_seconds_without_a_connection()
    {
        DateTimeOffset start = _realTime.GetUtcNow();

        Task<OrderReport> order = Follow((_, _) => new ConnectionEnd.Lost("away"));
        LetTimePass(order, TimeSpan.FromSeconds(29));
        Assert.False(order.IsCompleted);
        LetTimePass(order, TimeSpan.FromSeconds(2));

        Assert.Equal(OrderReport.Failed("No connection for 30 seconds: away"), await order);
        Assert.Equal([await order], _reports);
        Assert.Equal(TimeSpan.FromSeconds(30), _realTime.GetUtcNow() - start);
    }

    [Fact]
    public async Task The_30_seconds_start_again_after_each_answer()
    {
        // The connection stops for 20 seconds, comes back, and stops again for 20 seconds.
        Task<OrderReport> order = Follow((number, receive) =>
        {
            if (number == 20)
            {
                receive(_running);
            }

            return number < 40 ? new ConnectionEnd.Lost("away") : new ConnectionEnd.Ended(_done);
        });
        LetTimePass(order, TimeSpan.FromSeconds(45));

        Assert.Equal(_done, await order);
    }

    [Fact]
    public async Task An_order_is_failed_when_a_new_connection_has_no_answer_for_30_seconds()
    {
        TaskCompletionSource connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<OrderReport> order = FollowOpen(async (number, receive, end) =>
        {
            if (number == 1)
            {
                receive(_running);
                return new ConnectionEnd.Lost("away");
            }

            connected.SetResult();
            await Task.Delay(Timeout.Infinite, end);
            return new ConnectionEnd.Ended(_done);
        });
        // The second connection starts after a pause.
        _realTime.Advance(TimeSpan.FromSeconds(1));
        await connected.Task.WaitAsync(Cancellation);
        LetTimePass(order, TimeSpan.FromSeconds(29));
        Assert.False(order.IsCompleted);
        _realTime.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(
            OrderReport.Failed("No answer for 30 seconds after a lost connection: away"), await order);
        Assert.Equal([_running, await order], _reports);
    }

    [Fact]
    public async Task A_device_that_answered_on_the_new_connection_can_work_without_a_limit()
    {
        Task<OrderReport> order = FollowOpen(async (number, receive, end) =>
        {
            if (number == 2)
            {
                await Task.Delay(TimeSpan.FromSeconds(29), _realTime, end);
            }

            receive(_running);
            if (number == 1)
            {
                return new ConnectionEnd.Lost("away");
            }

            await Task.Delay(TimeSpan.FromSeconds(1000), _realTime, end);
            return new ConnectionEnd.Ended(_done);
        });
        LetTimePass(order, TimeSpan.FromSeconds(1100));

        Assert.Equal(_done, await order);
        Assert.Equal(2, _connections);
    }

    /// <summary>The device does not have the order yet, and the time for this has its own limit.
    /// </summary>
    [Fact]
    public async Task The_first_answer_to_an_order_has_no_limit_here()
    {
        Task<OrderReport> order = FollowOpen(async (_, _, end) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(100), _realTime, end);
            return new ConnectionEnd.Ended(_done);
        });
        LetTimePass(order, TimeSpan.FromSeconds(110));

        Assert.Equal(_done, await order);
    }

    [Fact]
    public async Task A_device_is_ready_after_its_first_answer()
    {
        int asked = 0;
        Task ready = DoWithoutContext(() => new ConnectionKeeper(_realTime).WaitUntilAnswerAsync(
            _ => Task.FromResult(++asked == 100), Cancellation));
        LetTimePass(ready, TimeSpan.FromSeconds(98));
        Assert.False(ready.IsCompleted);

        LetTimePass(ready, TimeSpan.FromSeconds(2));
        await ready;

        Assert.Equal(100, asked);
    }

    [Fact]
    public async Task The_scheduler_asks_again_when_a_device_does_not_answer_in_time()
    {
        int asked = 0;
        Task ready = DoWithoutContext(() => new ConnectionKeeper(_realTime).WaitUntilAnswerAsync(
            limit =>
            {
                TaskCompletionSource<bool> answer = new();
                if (++asked == 1)
                {
                    // Task.Delay would end on a different thread.
                    _ = limit.Register(() => answer.SetCanceled(limit));
                }
                else
                {
                    answer.SetResult(true);
                }

                return answer.Task;
            },
            Cancellation));

        LetTimePass(ready, TimeSpan.FromSeconds(1000));

        await ready;
        Assert.Equal(2, asked);
    }

    private Task<OrderReport> Follow(Func<int, Action<OrderReport>, ConnectionEnd> connect) =>
        FollowOpen((number, receive, _) => Task.FromResult(connect(number, receive)));

    /// <summary>Follows an order over connections that can stay open.</summary>
    private Task<OrderReport> FollowOpen(
        Func<int, Action<OrderReport>, CancellationToken, Task<ConnectionEnd>> connect) =>
        DoWithoutContext(() => new ConnectionKeeper(_realTime).FollowAsync(
            (receive, end) => connect(++_connections, receive, end), _reports.Add, Cancellation));

    /// <summary>Moves the time in steps. All work for a step is complete when its step ends.</summary>
    private void LetTimePass(Task work, TimeSpan duration)
    {
        for (int second = 0; second < duration.TotalSeconds && !work.IsCompleted; second++)
        {
            _ = DoWithoutContext(() =>
            {
                _realTime.Advance(TimeSpan.FromSeconds(1));
                return true;
            });
        }
    }

    /// <summary>With the context of the test, the work after a wait would go to a different thread. On a
    /// slow computer, the time would then move before this work.</summary>
    private static T DoWithoutContext<T>(Func<T> action)
    {
        SynchronizationContext? context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            return action();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }
}
