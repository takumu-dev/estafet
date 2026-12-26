namespace Estafet.Scheduler.Execution;

/// <summary>
/// Gives each order a number. A device does not do an order again if it knows the number, and a device
/// that stays on remembers the numbers of the runs before. Thus a number is unique in all runs.
/// </summary>
/// <remarks>
/// The numbers start with the seconds since the year 2000. Thus they are larger than all numbers of the
/// runs before, if a run has fewer orders than seconds and the computer has the correct date.
/// </remarks>
/// <param name="realTime">The time of the computer.</param>
internal sealed class OrderNumbers(TimeProvider realTime)
{
    private static readonly DateTimeOffset _zero = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The device APIs permit only positive numbers of 32 bits, which is sufficient until the
    /// year 2068.</summary>
    private int _last = (int)Math.Max(0, (realTime.GetUtcNow() - _zero).TotalSeconds);

    public int Next() => Interlocked.Increment(ref _last);
}
