namespace Estafet.Scheduler.Execution;

/// <summary>Stops the program after the run. Without this observer, the web page stays open.</summary>
/// <param name="lifetime">Stops the program.</param>
/// <param name="realTime">The time of the computer.</param>
internal sealed class StopAtEnd(IHostApplicationLifetime lifetime, TimeProvider realTime)
    : IRunObserver, IDisposable
{
    /// <summary>The program accepts no new connection after its stop. In this time, an open web page reads
    /// the end of the run.</summary>
    private static readonly TimeSpan _timeForPages = TimeSpan.FromSeconds(1);

    private ITimer? _stop;

    /// <summary>It is 0 only when all parts are complete.</summary>
    public int ExitCode { get; private set; } = 1;

    public void Observe(RunEvent runEvent)
    {
        if (runEvent is RunEnded end)
        {
            ExitCode = end.Outcome is RunOutcome.Done ? 0 : 1;
            // A short run on a fast clock can end before the web page is ready. A stop during the start
            // would be an error, so this waits until the start is complete.
            _ = lifetime.ApplicationStarted.Register(StopSoon);
        }
    }

    public void Dispose() => _stop?.Dispose();

    private void StopSoon() => _stop = realTime.CreateTimer(
        _ => lifetime.StopApplication(), null, _timeForPages, Timeout.InfiniteTimeSpan);
}
