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
    public IClockHold Hold() => new Work(this);

    private void JumpTo(TimeSpan time)
    {
        lock (_lock)
        {
            _now = time > _now ? time : _now;
        }
    }

    private sealed class Work(JumpingClock clock) : IClockHold
    {
        public Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            clock.JumpTo(time);
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            // This clock moves only when somebody waits, so it needs no hold.
        }
    }
}
