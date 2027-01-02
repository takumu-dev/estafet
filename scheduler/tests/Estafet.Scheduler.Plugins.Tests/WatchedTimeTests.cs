using Estafet.Scheduler.Plugins.Testing;

namespace Estafet.Scheduler.Plugins.Tests;

/// <summary>The tests of the plugins move their time with these numbers.</summary>
public sealed class WatchedTimeTests
{
    private readonly WatchedTime _time = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_shortest_wait_is_the_one_that_shows_what_the_code_does()
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(30), _time);
        Assert.Equal(TimeSpan.FromSeconds(30), _time.ShortestWait);

        var pause = Task.Delay(TimeSpan.FromSeconds(1), _time, Cancellation);
        Assert.Equal(TimeSpan.FromSeconds(1), _time.ShortestWait);

        _time.Advance(TimeSpan.FromSeconds(1));
        await pause;
        // The limit is nearer now, but it has the same length.
        Assert.Equal(TimeSpan.FromSeconds(30), _time.ShortestWait);
    }

    [Fact]
    public void A_limit_that_starts_again_is_a_new_wait()
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(15), _time);

        limit.CancelAfter(TimeSpan.FromSeconds(5));

        Assert.Equal((TimeSpan.FromSeconds(5), 2), (_time.ShortestWait, _time.StartedWaits));
    }

    [Fact]
    public async Task A_wait_that_ended_is_not_active()
    {
        using CancellationTokenSource removed = new(TimeSpan.FromSeconds(5), _time);
        removed.CancelAfter(Timeout.InfiniteTimeSpan);
        new CancellationTokenSource(TimeSpan.FromSeconds(5), _time).Dispose();
        using CancellationTokenSource over = new(TimeSpan.FromSeconds(5), _time);
        await using ITimer immediate =
            _time.CreateTimer(_ => { }, null, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.Null(_time.ShortestWait);
        Assert.Equal((false, true), (removed.IsCancellationRequested, over.IsCancellationRequested));
        await using ITimer repeated =
            _time.CreateTimer(_ => { }, null, TimeSpan.Zero, TimeSpan.FromSeconds(2));
        _time.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(TimeSpan.FromSeconds(2), _time.ShortestWait);
    }
}
