using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

/// <summary>Does complete runs in random factories with late steps, new parts and rejected parts.
/// </summary>
public sealed class WholeRunTests
{
    private static readonly string[] _possibleProblems = ["no free place", "no free reject place", "block each other"];

    [Fact]
    public async Task Each_part_gets_to_its_end_with_new_plans_during_the_run()
    {
        RandomFactory factories = new(20261228);
        (int runs, int failed, int plans) = (0, 0, 0);
        for (int number = 0; number < 300; number++)
        {
            RunFile run = WithArrivals(factories.Next(maxParts: 8), number);
            if (await DoAsync(run, number) is not (FakeFactory factory, var events))
            {
                continue;
            }

            Assert.True(factory.Error is null, $"Run {number}: {factory.Error}");
            runs++;
            plans += events.OfType<PlanMade>().Count();
            if (((RunEnded)events[^1]).Outcome is RunOutcome.Failed(_, string reason))
            {
                // Many of these factories have only one or two places in an area, so a new or a rejected
                // part can block the others.
                Assert.True(
                    _possibleProblems.Any(problem => reason.Contains(problem, StringComparison.Ordinal)),
                    $"Run {number}: {reason}");
                failed++;
                continue;
            }

            string[] rejected = [.. events.OfType<PartRejected>().Select(rejected => rejected.Part)];
            Assert.Empty(factory.Rejected.Except(rejected));
            Assert.All(run.Parts, part => Assert.Equal(
                (number, part.Name, rejected.Contains(part.Name) ? PlaceType.Reject : part.EndType),
                (number, part.Name, run.Places.Single(
                    place => place.Name == factory.PlaceOf(part.Name)).Type)));
            AssertTimeLimits(run, events);
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{runs} runs, {plans} plans, {failed} failed");
        Assert.InRange(plans, 3 * runs, 30 * runs);
        Assert.InRange(failed, 0, 0.12 * runs);
    }

    [Fact]
    public async Task The_same_run_has_the_same_events_each_time()
    {
        RandomFactory factories = new(20261229);
        for (int number = 0; number < 20; number++)
        {
            RunFile run = WithArrivals(factories.Next(maxParts: 8), number);

            (_, IReadOnlyList<RunEvent>? first) = await DoAsync(run, number) ?? default;
            (_, IReadOnlyList<RunEvent>? second) = await DoAsync(run, number) ?? default;

            Assert.Equal(first?.Select(TextOf), second?.Select(TextOf));
        }
    }

    /// <summary>A record does not show the steps of a plan.</summary>
    private static string TextOf(RunEvent runEvent) => runEvent is PlanMade planMade
        ? $"{planMade.Plan.Reason} {planMade.Quality} {string.Join(", ", planMade.Plan.Steps)}"
        : runEvent.ToString();

    private static RunFile WithArrivals(RunFile run, int seed)
    {
        Random random = new(seed);
        return run with
        {
            Parts =
            [
                .. run.Parts.Select(part => random.Next(4) == 0
                    ? part with { Arrival = TimeSpan.FromSeconds(random.Next(1000)) }
                    : part),
            ],
        };
    }

    /// <summary>Returns null when the factory has no first plan.</summary>
    private static async Task<(FakeFactory Factory, IReadOnlyList<RunEvent> Events)?> DoAsync(
        RunFile run, int seed)
    {
        if (new Planner(new NoOptimizer()).MakePlan(run) is not PlanningResult.Found first)
        {
            return null;
        }

        EventClock clock = new();
        FakeFactory factory = new(run, clock, seed);
        EventRecorder recorder = new();
        RunEventPublisher events = new([recorder]);
        Plan plan = new(1, "First plan", TimeSpan.Zero, first.Best.Steps);
        PlanKeeper keeper = new(
            run,
            plan,
            new PlanUpdater(new NoOptimizer(), PlanUpdater.StandardCost, TimeProvider.System),
            clock,
            events,
            new FakeTimeProvider());
        Executor executor = new(
            factory.Devices, clock, Example.OrderNumbers(), events, keeper, new SpareParts(run),
            new StepLimits(run.LongestDelay, clock, new FakeTimeProvider()));
        Task<RunEnded> execution;
        using (clock.Hold())
        {
            execution = executor.ExecuteAsync(plan, Cancellation, Cancellation);
        }

        events.Publish(await execution.WaitAsync(TimeSpan.FromSeconds(20), Cancellation));
        return (factory, recorder.Events);
    }

    /// <summary>A part that waited too long must not get the next process.</summary>
    private static void AssertTimeLimits(RunFile run, IReadOnlyList<RunEvent> events)
    {
        Dictionary<string, (string Type, TimeSpan End)> last = [];
        foreach (RunEvent runEvent in events)
        {
            switch (runEvent)
            {
                case StepStarted(TimeSpan time, _, ProcessStep step)
                    when last.TryGetValue(step.Part, out (string Type, TimeSpan End) earlier):
                    TimeLimit? limit = run.TimeLimits.FirstOrDefault(
                        limit => limit.After == earlier.Type && limit.Before == TypeOf(step));
                    Assert.True(limit is null || time - earlier.End <= limit.Maximum);
                    break;
                case StepEnded(TimeSpan time, _, ProcessStep step, _):
                    last[step.Part] = (TypeOf(step), time);
                    break;
                default:
                    break;
            }
        }

        string TypeOf(ProcessStep step) =>
            run.Machines.Single(machine => machine.Name == step.Device).Type;
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;
}
