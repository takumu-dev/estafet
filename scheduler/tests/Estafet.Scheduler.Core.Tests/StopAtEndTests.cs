using Estafet.Scheduler.Execution;
using Microsoft.Extensions.Hosting;

namespace Estafet.Scheduler.Tests;

public sealed class StopAtEndTests
{
    /// <summary>A short run on a fast clock can end before the web page is ready. A stop during the
    /// start would be an error of the program.</summary>
    [Fact]
    public void The_program_stops_only_after_its_start_is_complete()
    {
        using FakeLifetime program = new();
        StopAtEnd end = new(program);

        end.Observe(new RunEnded(TimeSpan.FromSeconds(1), new RunOutcome.Done()));
        Assert.False(program.IsStopped);
        program.CompleteStart();

        Assert.True(program.IsStopped);
        Assert.Equal(0, end.ExitCode);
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
