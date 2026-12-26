using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Plugins.Testing;
using Estafet.Scheduler.WebApi;

namespace Estafet.Scheduler.Tests;

/// <summary>The tests of the web API show the correct changes. These are the wrong ones.</summary>
public sealed class RunViewTests
{
    private readonly RunView _view = new(Example.Run(), new JumpingClock());

    [Fact]
    public void A_run_that_ended_does_not_start_again()
    {
        _view.Observe(new RunStarted(TimeSpan.FromSeconds(1)));
        _view.Observe(new RunEnded(TimeSpan.FromSeconds(2), new RunOutcome.Done()));

        _ = Assert.Throws<InvalidOperationException>(
            () => _view.Observe(new RunStarted(TimeSpan.FromSeconds(3))));
        Assert.Equal(RunState.Done, _view.Read().State);
    }

    [Fact]
    public void A_run_cannot_be_done_before_it_starts() =>
        Assert.Throws<InvalidOperationException>(
            () => _view.Observe(new RunEnded(TimeSpan.FromSeconds(1), new RunOutcome.Done())));
}
