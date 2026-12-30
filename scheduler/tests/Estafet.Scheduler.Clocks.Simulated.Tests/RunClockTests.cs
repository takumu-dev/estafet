using Estafet.Scheduler.Plugins;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Clocks.Simulated.Tests;

public sealed class RunClockTests
{
    private readonly RunClock _clock = new(TimeProvider.System);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_clock_wakes_only_those_who_wait_for_a_time_that_is_over()
    {
        Task third = WaitAsync(3);
        Task first = WaitAsync(1);
        Task second = WaitAsync(2);

        _clock.AdvanceTo(TimeSpan.FromSeconds(2));
        await Task.WhenAll(first, second);

        Assert.False(third.IsCompleted);
        _clock.AdvanceTo(TimeSpan.FromSeconds(3));
        await third;
    }

    [Fact]
    public void The_clock_never_goes_back()
    {
        _clock.AdvanceTo(TimeSpan.FromSeconds(5));
        _clock.AdvanceTo(TimeSpan.FromSeconds(4));

        Assert.Equal(TimeSpan.FromSeconds(5), _clock.Now);
        Assert.True(WaitAsync(5).IsCompletedSuccessfully);
    }

    [Fact]
    public async Task A_wait_can_be_cancelled()
    {
        using CancellationTokenSource stop = new();
        Task wait = _clock.Hold().WaitUntilAsync(TimeSpan.FromSeconds(1), stop.Token);

        await stop.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
        // The cancelled wait does not disturb the clock.
        _clock.AdvanceTo(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task The_scheduler_is_idle_when_all_work_ended()
    {
        IClockHold first = _clock.Hold();
        IClockHold second = _clock.Hold();
        Task<bool> idle = WaitUntilIdleAsync();

        first.Dispose();
        // A second end of the same work does not end the other work.
        first.Dispose();
        await Task.Delay(20, Cancellation);
        Assert.False(idle.IsCompleted, "The scheduler is idle too early.");
        second.Dispose();

        Assert.True(await idle);
        Assert.False(await WaitUntilIdleAsync(), "There was no more work.");
    }

    [Fact]
    public async Task The_scheduler_is_idle_during_a_wait_and_not_after_it()
    {
        IClockHold hold = _clock.Hold();
        Task wait = hold.WaitUntilAsync(TimeSpan.FromSeconds(2), Cancellation);
        Assert.True(await WaitUntilIdleAsync());

        _clock.AdvanceTo(TimeSpan.FromSeconds(2));
        Task<bool> idle = WaitUntilIdleAsync();
        await wait;
        await Task.Delay(20, Cancellation);
        Assert.False(idle.IsCompleted, "The work after the wait does not count.");
        hold.Dispose();

        Assert.True(await idle);
    }

    [Fact]
    public async Task Work_that_was_cancelled_during_a_wait_counts_until_its_end()
    {
        using CancellationTokenSource stop = new();
        IClockHold hold = _clock.Hold();
        Task wait = hold.WaitUntilAsync(TimeSpan.FromSeconds(1), stop.Token);
        await stop.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);

        Task<bool> idle = WaitUntilIdleAsync();
        Assert.False(idle.IsCompleted, "The work did not end.");
        hold.Dispose();

        Assert.True(await idle);
    }

    [Fact]
    public async Task The_scheduler_is_not_idle_before_it_got_all_reports()
    {
        _clock.CountReport(7);
        Task<bool> idle = WaitUntilIdleAsync(KeyValuePair.Create(7, 2));

        _clock.CountReport(8);
        await Task.Delay(20, Cancellation);
        Assert.False(idle.IsCompleted, "One report is not here.");
        _clock.CountReport(7);

        _ = await idle;
    }

    [Fact]
    public async Task A_lost_report_does_not_stop_the_clock_for_ever()
    {
        FakeTimeProvider realTime = new();
        RunClock clock = new(realTime);
        Task<bool> idle = clock.WaitUntilIdleAsync([KeyValuePair.Create(7, 1)], Cancellation);

        realTime.Advance(TimeSpan.FromSeconds(10));

        Assert.False(await idle.WaitAsync(TimeSpan.FromSeconds(10), Cancellation));
    }

    private Task<bool> WaitUntilIdleAsync(params KeyValuePair<int, int>[] reports) =>
        _clock.WaitUntilIdleAsync(reports, Cancellation);

    private Task WaitAsync(int seconds) =>
        _clock.Hold().WaitUntilAsync(TimeSpan.FromSeconds(seconds), Cancellation);
}
