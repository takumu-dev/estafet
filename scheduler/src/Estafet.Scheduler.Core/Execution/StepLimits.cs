using System.Globalization;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Execution;

/// <summary>Knows how long each step of a run can take.</summary>
/// <param name="longestDelay">How much longer than planned a step can take.</param>
/// <param name="clock">The clock of the run.</param>
/// <param name="realTime">The time of the computer.</param>
internal sealed class StepLimits(TimeSpan longestDelay, IRunClock clock, TimeProvider realTime)
{
    /// <summary>Starts to measure the time of a step that starts now.</summary>
    public StepLimit Start(PlannedStep step) =>
        new(step, step.MaximumTime(longestDelay), clock, realTime);
}

/// <summary>
/// Measures the time of one step. Until the device accepts the order, the time of the computer counts,
/// because the clock of the run can stand still until then. After this, only the clock of the run counts,
/// so the result is the same in each run.
/// </summary>
internal sealed class StepLimit : IDisposable
{
    /// <summary>A device has this time to accept an order, also when the maximum time of the step is
    /// shorter. A lost connection must get its own error first, and a slow computer must not change the
    /// result of a run.</summary>
    private static readonly TimeSpan _leastTimeToAccept = TimeSpan.FromMinutes(1);

    private readonly TaskCompletionSource<OrderReport> _reached =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _accepted =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stop = new();
    private readonly ITimer _timeToAccept;

    public StepLimit(PlannedStep step, TimeSpan maximum, IRunClock clock, TimeProvider realTime)
    {
        End = clock.Now + maximum;
        NotEnded = OrderReport.Failed(
            $"The device {step.Device} did not end step {step.Number} of part {step.Part} in its maximum "
            + $"time of {Seconds(maximum)} seconds.") with
        { EndedAt = End };
        TimeSpan toAccept = PlanTime.Latest(maximum, _leastTimeToAccept);
        var notAccepted = OrderReport.Failed(
            $"The device {step.Device} did not accept step {step.Number} of part {step.Part} in "
            + $"{Seconds(toAccept)} seconds.");
        _timeToAccept = realTime.CreateTimer(
            _ => _reached.TrySetResult(notAccepted), state: null, toAccept, Timeout.InfiniteTimeSpan);
        _ = WatchClockAsync(clock.Hold(), _stop.Token);
    }

    /// <summary>The last time of the run at which the step can end.</summary>
    public TimeSpan End { get; }

    /// <summary>The last report of a step that needs more than its maximum time.</summary>
    public OrderReport NotEnded { get; }

    /// <summary>Completes when the step needs too much time, with the last report of the step. The clock
    /// of the run then stands still until the disposal.</summary>
    public Task<OrderReport> Reached => _reached.Task;

    /// <summary>The device has the order. From now on, only the clock of the run counts.</summary>
    public void Accept()
    {
        _timeToAccept.Dispose();
        _ = _accepted.TrySetResult();
    }

    public void Dispose()
    {
        _timeToAccept.Dispose();
        _stop.Cancel();
        _stop.Dispose();
    }

    private static string Seconds(TimeSpan time) =>
        time.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);

    private async Task WatchClockAsync(IClockHold hold, CancellationToken stop)
    {
        using (hold)
        {
            // A step that ends exactly at its maximum time is not too long.
            await ((Task)hold.WaitUntilAsync(End + TimeSpan.FromTicks(1), stop))
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await _accepted.Task.WaitAsync(stop)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!stop.IsCancellationRequested)
            {
                _ = _reached.TrySetResult(NotEnded);
                await Task.Delay(Timeout.Infinite, stop)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }
}
