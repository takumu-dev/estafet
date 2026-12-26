using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Execution;

/// <summary>Reports how the connection to the clock of the run ended.</summary>
internal delegate Task<string> FollowClock(CancellationToken cancellationToken);

/// <summary>Does one run: waits for the devices, makes the plan and starts the executor.</summary>
internal sealed class RunDirector(
    RunFile run,
    DeviceSet devices,
    IRunClock clock,
    FollowClock followClock,
    RunEventPublisher events,
    TimeProvider realTime) : BackgroundService
{
    /// <summary>
    /// How long the active orders can continue after the user stops the scheduler. A movement of an
    /// arm needs less time, so no arm stops with a part in the air.
    /// </summary>
    public static readonly TimeSpan ActiveOrderLimit = TimeSpan.FromSeconds(30);

    /// <summary>A device that starts at the same time as the scheduler needs less time.</summary>
    private static readonly TimeSpan _answerLimit = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using CancellationTokenSource abort = new();
        using CancellationTokenSource runEnd = new();
        using CancellationTokenRegistration onStop =
            stoppingToken.Register(() => abort.CancelAfter(ActiveOrderLimit));

        Task<string> lostClock = followClock(runEnd.Token);
        Task<RunOutcome> directing = DirectAsync(stoppingToken, abort.Token);
        RunOutcome outcome;
        if (await Task.WhenAny(directing, lostClock) == lostClock)
        {
            // Without the clock, nobody can know when a step ends.
            string reason = await lostClock;
            await abort.CancelAsync();
            _ = await directing;
            outcome = new RunOutcome.Failed("world", reason);
        }
        else
        {
            outcome = await directing;
        }

        events.Publish(new RunEnded(clock.Now, outcome));
        await runEnd.CancelAsync();
        await ((Task)lostClock).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private async Task<RunOutcome> DirectAsync(CancellationToken stop, CancellationToken abort)
    {
        using var either =
            CancellationTokenSource.CreateLinkedTokenSource(stop, abort);
        try
        {
            await clock.WaitUntilAsync(TimeSpan.FromTicks(1), either.Token);
            await Task.WhenAll(
                devices.All.Select(device => WaitUntilReadyAsync(device, either.Token)));
        }
        catch (OperationCanceledException) when (either.IsCancellationRequested)
        {
            return new RunOutcome.Stopped();
        }

        TimeSpan now = clock.Now;
        switch (SequencePlanner.MakePlan(run, now))
        {
            case PlanningResult.Found(IReadOnlyList<PlannedStep> steps):
                Plan plan = new(1, "First plan", now, steps);
                events.Publish(new PlanMade(now, plan));
                events.Publish(new RunStarted(now));
                return await new Executor(devices, clock, events).ExecuteAsync(plan, stop, abort);
            case PlanningResult.NotPossible(string reason):
                return new RunOutcome.Failed(null, reason);
            default:
                throw new InvalidOperationException("The result of the planner is unknown.");
        }
    }

    private async Task WaitUntilReadyAsync(IDevice device, CancellationToken cancellationToken)
    {
        Task ready = device.WaitUntilReadyAsync(cancellationToken);
        try
        {
            await ready.WaitAsync(_answerLimit, realTime, cancellationToken);
        }
        catch (TimeoutException)
        {
            string address = run.Devices.Single(entry => entry.Name == device.Name).Address;
            events.Publish(new DeviceSilent(clock.Now, device.Name, address));
            await ready;
        }

        events.Publish(new DeviceReady(clock.Now, device.Name));
    }
}
