namespace Estafet.Scheduler.Planning;

/// <summary>The planners use only full tenths of a second, because the solver needs whole numbers.
/// </summary>
internal static class PlanTime
{
    private const long _unit = TimeSpan.TicksPerMillisecond * 100;

    /// <summary>Returns the next full tenth of a second, so that a step is never too short.</summary>
    public static TimeSpan RoundUp(TimeSpan time) => FromUnits((time.Ticks + _unit - 1) / _unit);

    /// <summary>Returns the last full tenth of a second, so that a limit is never too long. A time in the
    /// past becomes earlier.</summary>
    public static TimeSpan RoundDown(TimeSpan time) =>
        FromUnits((long)Math.Floor((decimal)time.Ticks / _unit));

    public static TimeSpan Latest(params ReadOnlySpan<TimeSpan> times)
    {
        TimeSpan latest = times[0];
        foreach (TimeSpan time in times)
        {
            latest = time > latest ? time : latest;
        }

        return latest;
    }

    public static long ToUnits(TimeSpan time) => time.Ticks / _unit;

    public static TimeSpan FromUnits(long units) => new(units * _unit);
}
