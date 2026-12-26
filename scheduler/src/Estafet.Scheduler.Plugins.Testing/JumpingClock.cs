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

    /// <summary>The number of works that hold the clock now.</summary>
    public int Holds { get; private set; }

    /// <summary>How many times the clock could move, because no work held it.</summary>
    public int TimesFree { get; private set; }

    /// <inheritdoc/>
    public IClockHold Hold()
    {
        Take();
        return new Work(this);
    }

    private void Take()
    {
        lock (_lock)
        {
            Holds++;
        }
    }

    private void Release()
    {
        lock (_lock)
        {
            Holds--;
            TimesFree += Holds == 0 ? 1 : 0;
        }
    }

    private void JumpTo(TimeSpan time)
    {
        lock (_lock)
        {
            _now = time > _now ? time : _now;
        }
    }

    private sealed class Work(JumpingClock clock) : IClockHold
    {
        private bool _isReleased;

        public Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            clock.Release();
            clock.JumpTo(time);
            clock.Take();
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            if (!_isReleased)
            {
                _isReleased = true;
                clock.Release();
            }
        }
    }
}
