using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Execution;

/// <summary>Does one run: waits for the devices, makes the plan and starts the executor.</summary>
internal sealed class RunDirector(
    RunFile run,
    DeviceSet devices,
    IRunningClock clock,
    OrderNumbers numbers,
    Planner planner,
    PlanUpdater updater,
    RunEventPublisher events,
    TimeProvider realTime) : BackgroundService
{
    /// <summary>
    /// How long the active orders can continue after the user stops the scheduler. A movement of an
    /// arm or a storage robot needs less time, so none of them stops with a part in the air. The trip of
    /// a vehicle can need more time. The vehicle then ends it without the scheduler.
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

        // The director waits for the first time before the clock starts, so that it gets this time.
        Task<RunEnded> directing = DirectAsync(stoppingToken, abort.Token);
        Task<string> lostClock = clock.RunAsync(runEnd.Token);
        RunEnded end;
        if (await Task.WhenAny(directing, lostClock) == lostClock)
        {
            // Without the clock, nobody can know when a step ends.
            string reason = await lostClock;
            await abort.CancelAsync();
            _ = await directing;
            end = new RunEnded(clock.Now, new RunOutcome.Failed(null, reason));
        }
        else
        {
            end = await directing;
        }

        events.Publish(end);
        await runEnd.CancelAsync();
        await ((Task)lostClock).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private async Task<RunEnded> DirectAsync(CancellationToken stop, CancellationToken abort)
    {
        using var either =
            CancellationTokenSource.CreateLinkedTokenSource(stop, abort);
        // The run starts at the first time of the clock, also when the devices need real time to start
        // or when the planner needs it.
        using IClockHold hold = clock.Hold();
        try
        {
            // The clock can depend on a program that starts later.
            await hold.WaitUntilAsync(TimeSpan.FromTicks(1), either.Token);
            await Task.WhenAll(
                devices.All.Select(device => WaitUntilReadyAsync(device, either.Token)));
        }
        catch (OperationCanceledException) when (either.IsCancellationRequested)
        {
            return new RunEnded(clock.Now, new RunOutcome.Stopped());
        }

        PlanningResult result;
        try
        {
            // The search needs some seconds of the computer. A stop does not wait for it.
            result = await Task.Run(() => planner.MakePlan(run), either.Token)
                .WaitAsync(either.Token);
        }
        catch (OperationCanceledException) when (either.IsCancellationRequested)
        {
            return new RunEnded(clock.Now, new RunOutcome.Stopped());
        }

        // A clock that nobody can stop went on during the search.
        TimeSpan now = clock.Now;
        switch (result)
        {
            case PlanningResult.Found found:
                Plan plan = new(
                    1, "First plan", now, [.. found.Best.Steps.Select(step => step.Later(now))]);
                events.Publish(new PlanMade(
                    now,
                    plan,
                    found.Best.Quality,
                    found.SimpleRule?.Quality,
                    found.Error,
                    found.StoppedByTime));
                events.Publish(new RunStarted(now));
                PlanKeeper keeper = new(run, plan, updater, clock, events, realTime);
                Executor executor = new(
                    devices,
                    clock,
                    numbers,
                    events,
                    keeper,
                    new StepLimits(run.LongestDelay, clock, realTime));
                Task<RunEnded> execution = executor.ExecuteAsync(plan, stop, abort);
                hold.Dispose();
                return await execution;
            case PlanningResult.NotPossible(string reason):
                return new RunEnded(now, new RunOutcome.Failed(null, reason));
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
