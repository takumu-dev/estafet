using Estafet.Scheduler.Clocks;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

public sealed class RealClockTests
{
    private readonly FakeTimeProvider _realTime = new();
    private readonly RealClock _clock;

    public RealClockTests()
    {
        _realTime.Advance(TimeSpan.FromHours(3));
        _clock = new RealClock(_realTime);
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void The_clock_starts_at_zero_and_moves_with_the_computer()
    {
        Assert.Equal(TimeSpan.Zero, _clock.Now);

        _realTime.Advance(TimeSpan.FromSeconds(2.5));

        Assert.Equal(TimeSpan.FromSeconds(2.5), _clock.Now);
    }

    [Fact]
    public async Task A_wait_ends_when_the_clock_shows_its_time_and_not_before()
    {
        Task wait = _clock.Hold().WaitUntilAsync(TimeSpan.FromSeconds(2), Cancellation);

        _realTime.Advance(TimeSpan.FromSeconds(1.9));
        await Task.Delay(20, Cancellation);
        Assert.False(wait.IsCompleted, "The wait ended too early.");
        _realTime.Advance(TimeSpan.FromSeconds(0.1));

        await wait.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
    }

    /// <summary>The timers of the computer do not count a part of a millisecond.</summary>
    [Fact]
    public async Task A_wait_for_a_very_short_time_does_not_end_too_early()
    {
        Task wait = _clock.Hold().WaitUntilAsync(TimeSpan.FromTicks(1), Cancellation);

        await Task.Delay(20, Cancellation);
        Assert.False(wait.IsCompleted, "The wait ended before the clock moved.");
        _realTime.Advance(TimeSpan.FromMilliseconds(1));

        await wait.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
    }

    [Fact]
    public async Task A_wait_for_a_time_that_is_over_ends_immediately()
    {
        _realTime.Advance(TimeSpan.FromSeconds(5));

        await _clock.Hold().WaitUntilAsync(TimeSpan.FromSeconds(4), Cancellation)
            .WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
    }

    [Fact]
    public async Task A_wait_can_be_cancelled()
    {
        using CancellationTokenSource stop = new();
        Task wait = _clock.Hold().WaitUntilAsync(TimeSpan.FromSeconds(1), stop.Token);

        await stop.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }

    [Fact]
    public async Task The_clock_goes_on_until_the_scheduler_stops_it()
    {
        using CancellationTokenSource stop = new();
        Task<ClockEnd> running = _clock.RunAsync(TimeSpan.FromMinutes(1), stop.Token);

        _realTime.Advance(TimeSpan.FromDays(40));
        await Task.Delay(20, Cancellation);
        Assert.False(running.IsCompleted, "The clock ended by itself.");
        await stop.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }
}
