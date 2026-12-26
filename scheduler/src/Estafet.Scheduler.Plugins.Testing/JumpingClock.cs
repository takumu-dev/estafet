namespace Estafet.Scheduler.Plugins.Testing;

/// <summary>A clock of the run that jumps to each time that somebody waits for.</summary>
public sealed class JumpingClock : IRunClock
{
    private readonly Lock _lock = new();
    private TimeSpan _now;

    /// <inheritdoc/>
    public TimeSpan Now
    {
        get
        {
            lock (_lock)
            {
                return _now;
            }
        }
    }

    /// <inheritdoc/>
    public Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            _now = time > _now ? time : _now;
        }

        return Task.CompletedTask;
    }
}
