namespace Estafet.Scheduler.Plugins.Spulvana;

/// <summary>
/// Makes the expected end of one order from the remaining seconds in the register. The register has
/// full seconds, so each answer gives a slightly different end. This is not a new end, and people must
/// not see it as a change.
/// </summary>
internal sealed class RemainingTime
{
    // The rounding makes a difference of 1 second. Also the clocks of the two programs are not
    // equal at each moment.
    private static readonly TimeSpan _largestError = TimeSpan.FromSeconds(1.5);

    private TimeSpan? _end;

    /// <summary>When the order ends, or null if the wash did not tell a time that the register can show.
    /// </summary>
    /// <param name="now">The time of the answer.</param>
    /// <param name="seconds">The remaining seconds in the answer.</param>
    public TimeSpan? ExpectedEnd(TimeSpan now, ushort seconds)
    {
        if (seconds == ushort.MaxValue)
        {
            return null;
        }

        // A late wash has no remaining time and continues. It does not know its new end.
        if (seconds == 0)
        {
            return _end;
        }

        TimeSpan end = now + TimeSpan.FromSeconds(seconds);
        if (_end is not TimeSpan known || (end - known).Duration() > _largestError)
        {
            _end = end;
        }

        return _end;
    }
}
