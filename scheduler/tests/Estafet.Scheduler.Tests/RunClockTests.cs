using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

public sealed class RunClockTests
{
    private readonly RunClock _clock = new();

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
        Task wait = _clock.WaitUntilAsync(TimeSpan.FromSeconds(1), stop.Token);

        await stop.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
        // The cancelled wait does not disturb the clock.
        _clock.AdvanceTo(TimeSpan.FromSeconds(2));
    }

    private Task WaitAsync(int seconds) =>
        _clock.WaitUntilAsync(TimeSpan.FromSeconds(seconds), Cancellation);
}
