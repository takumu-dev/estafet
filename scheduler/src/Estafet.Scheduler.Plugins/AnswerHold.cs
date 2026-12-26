namespace Estafet.Scheduler.Plugins;

/// <summary>
/// Holds the clock of the run while a plugin has no answer to its order. A plugin that gets the states
/// of its order from the device needs it: the clock must stand still from the question until the
/// answer and again from a lost connection until the next answer. While the device does the order, the
/// clock must move.
/// </summary>
/// <param name="clock">The clock of the run.</param>
public sealed class AnswerHold(IRunClock clock) : IDisposable
{
    private IClockHold? _hold = clock.Hold();

    /// <summary>There is no answer now, so the clock stands still.</summary>
    public void Ask() => _hold ??= clock.Hold();

    /// <summary>The device has the order, so the clock can go on.</summary>
    public void Answered()
    {
        _hold?.Dispose();
        _hold = null;
    }

    /// <inheritdoc/>
    public void Dispose() => Answered();
}
