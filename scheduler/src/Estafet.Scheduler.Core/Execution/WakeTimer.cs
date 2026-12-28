using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Execution;

/// <summary>Tells one time of the clock of the run. A new time replaces the one before.</summary>
/// <param name="clock">The clock of the run.</param>
/// <param name="onTime">Gets the hold of the clock at this time, and must release it.</param>
internal sealed class WakeTimer(IRunClock clock, Action<IClockHold> onTime) : IDisposable
{
    private CancellationTokenSource? _cancel;
    private TimeSpan? _time;

    /// <summary>A time is set, and it did not come yet or nobody set the next one.</summary>
    public bool IsActive => _time is not null;

    /// <summary>Sets the next time, or none.</summary>
    public void Set(TimeSpan? time)
    {
        if (time == _time && time > clock.Now)
        {
            return;
        }

        Dispose();
        _time = time;
        if (time is TimeSpan next)
        {
            _cancel = new CancellationTokenSource();
            _ = WaitAsync(next, _cancel.Token);
        }
    }

    public void Dispose()
    {
        _cancel?.Cancel();
        _cancel?.Dispose();
        _cancel = null;
    }

    private async Task WaitAsync(TimeSpan time, CancellationToken cancellationToken)
    {
        IClockHold hold = clock.Hold();
        await ((Task)hold.WaitUntilAsync(time, cancellationToken))
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (cancellationToken.IsCancellationRequested)
        {
            hold.Dispose();
            return;
        }

        onTime(hold);
    }
}
