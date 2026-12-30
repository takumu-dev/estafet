using Estafet.Scheduler.Execution;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

public sealed class StopAtEndTests
{
    /// <summary>A short run on a fast clock can end before the web page is ready. A stop during the
    /// start would be an error of the program.</summary>
    [Fact]
    public void The_program_stops_only_after_its_start_is_complete()
    {
        FakeTimeProvider realTime = new();
        using FakeLifetime program = new();
        using StopAtEnd end = new(program, realTime);

        end.Observe(new RunEnded(TimeSpan.FromSeconds(1), new RunOutcome.Done()));
        realTime.Advance(TimeSpan.FromMinutes(1));
        Assert.False(program.IsStopped);
        program.CompleteStart();
        realTime.Advance(TimeSpan.FromSeconds(1));

        Assert.True(program.IsStopped);
        Assert.Equal(0, end.ExitCode);
    }

    [Fact]
    public void An_open_web_page_has_time_to_read_the_end_of_the_run()
    {
        FakeTimeProvider realTime = new();
        using FakeLifetime program = new();
        using StopAtEnd end = new(program, realTime);
        program.CompleteStart();

        end.Observe(new RunEnded(TimeSpan.FromSeconds(1), new RunOutcome.Done()));
        realTime.Advance(TimeSpan.FromSeconds(0.9));
        Assert.False(program.IsStopped);
        realTime.Advance(TimeSpan.FromSeconds(0.1));

        Assert.True(program.IsStopped);
    }

    private sealed class FakeLifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _started = new();

        public bool IsStopped { get; private set; }

        public CancellationToken ApplicationStarted => _started.Token;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void CompleteStart() => _started.Cancel();

        public void StopApplication() => IsStopped = true;

        public void Dispose() => _started.Dispose();
    }
}
