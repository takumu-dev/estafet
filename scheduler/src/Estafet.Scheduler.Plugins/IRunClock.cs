namespace Estafet.Scheduler.Plugins;

/// <summary>The time of the run. The logic waits on this clock, not on the computer clock.</summary>
public interface IRunClock
{
    /// <summary>The time since the start of the clock.</summary>
    TimeSpan Now { get; }

    /// <summary>Waits until the clock shows this time or a later one.</summary>
    /// <param name="time">The time since the start of the clock.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    Task WaitUntilAsync(TimeSpan time, CancellationToken cancellationToken);
}
