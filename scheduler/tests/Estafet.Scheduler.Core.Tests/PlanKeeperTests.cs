using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

/// <summary>These tests show when a run gets a new plan, and what the run says about the reason. One
/// arm brings each part to a machine and back.</summary>
public sealed class PlanKeeperTests : IDisposable
{
    private static readonly TimeSpan _moment = TimeSpan.FromTicks(1);
    private readonly TestClock _clock = new();
    private readonly EventRecorder _recorder = new();
    private readonly FakeTimeProvider _realTime = new();
    private readonly EndlessOptimizer _endless = new();

    public void Dispose()
    {
        _endless.End.Set();
        _endless.Dispose();
    }

    [Fact]
    public async Task A_step_that_is_more_than_5_seconds_late_gets_a_new_plan_with_the_reason()
    {
        (PlanKeeper keeper, Plan plan) = Start(RunWith(parts: 2));
        PlannedStep move = Do(keeper, plan.Steps[0], Seconds(17));
        keeper.Start(plan.Steps[1], move.End);
        TimeSpan end = plan.Steps[1].End;

        _ = keeper.Look(end + Seconds(5));
        Assert.False(keeper.NeedsPlan(end + Seconds(5) + _moment));

        TimeSpan late = end + Seconds(5) + _moment;
        Assert.Equal(late + _moment, keeper.Look(late));
        Assert.False(keeper.NeedsPlan(late));
        Assert.True(keeper.NeedsPlan(late + _moment));

        Plan next = await MakePlanAsync(keeper, late + _moment);
        Assert.Equal((2, "The part B1 is late at inspection-1."), (next.Number, next.Reason));
        // The machine does not say when it is ready, so the plan uses one more minute.
        PlannedStep unload = next.Steps.First(step => step.Part == "B1");
        AssertNear(end + TimeSpan.FromMinutes(1), unload.Start);
        // The steps that started are not in the new plan, and each number is unique.
        Assert.Equal(plan.Steps[^1].Number + 1, next.Steps[0].Number);
        Assert.Equal(plan.Steps.Count - 2, next.Steps.Count);
    }

    [Fact]
    public async Task A_late_step_without_an_end_gets_one_more_minute_again_and_again()
    {
        (PlanKeeper keeper, Plan plan) = Start(RunWith(parts: 1));
        PlannedStep move = Do(keeper, plan.Steps[0], Seconds(17));
        keeper.Start(plan.Steps[1], move.End);
        TimeSpan now = plan.Steps[1].End;
        for (int minutes = 1; minutes <= 3; minutes++)
        {
            while (!keeper.NeedsPlan(now))
            {
                now = Assert.IsType<TimeSpan>(keeper.Look(now));
            }

            Plan next = await MakePlanAsync(keeper, now);

            AssertNear(plan.Steps[1].End + TimeSpan.FromMinutes(minutes), next.Steps[0].Start);
        }
    }

    /// <summary>After its maximum time, the step is failed. So no plan expects a later end.</summary>
    [Fact]
    public async Task A_late_step_gets_no_more_time_than_its_maximum()
    {
        (PlanKeeper keeper, Plan plan) =
            Start(RunWith(parts: 1) with { LongestDelay = Seconds(90) });
        PlannedStep move = Do(keeper, plan.Steps[0], Seconds(17));
        keeper.Start(plan.Steps[1], move.End);
        TimeSpan end = plan.Steps[1].End;

        _ = keeper.Look(end + Seconds(5) + _moment);
        Plan next = await MakePlanAsync(keeper, end + Seconds(6));
        AssertNear(end + Seconds(60), next.Steps[0].Start);
        _ = keeper.Look(end + Seconds(60) + _moment);
        next = await MakePlanAsync(keeper, end + Seconds(61));
        AssertNear(end + Seconds(90), next.Steps[0].Start);

        Assert.Null(keeper.Look(end + Seconds(62)));
        Assert.Null(keeper.Look(end + Seconds(90)));
        Assert.False(keeper.NeedsPlan(end + Seconds(91)));
    }

    [Fact]
    public async Task A_device_that_says_a_much_later_end_gets_no_more_time_than_the_maximum()
    {
        (PlanKeeper keeper, Plan plan) =
            Start(RunWith(parts: 1) with { LongestDelay = Seconds(90) });
        keeper.Start(plan.Steps[0], TimeSpan.Zero);

        keeper.Report(
            plan.Steps[0], new OrderReport(OrderState.Running, ExpectedEnd: TimeSpan.FromHours(2)));
        Assert.Equal(Seconds(1) + _moment, keeper.Look(Seconds(1)));
        Plan next = await MakePlanAsync(keeper, Seconds(2));

        AssertNear(plan.Steps[0].End + Seconds(90), next.Steps[0].Start);
        Assert.Null(keeper.Look(Seconds(3)));
    }

    [Fact]
    public void A_device_that_says_a_later_end_causes_a_new_plan_immediately()
    {
        (PlanKeeper keeper, Plan plan) = Start(RunWith(parts: 1));
        keeper.Start(plan.Steps[0], TimeSpan.Zero);

        keeper.Report(
            plan.Steps[0], new OrderReport(OrderState.Running, ExpectedEnd: plan.Steps[0].End + Seconds(5)));
        _ = keeper.Look(Seconds(1));
        Assert.False(keeper.NeedsPlan(Seconds(2)));
        keeper.Report(
            plan.Steps[0], new OrderReport(OrderState.Running, ExpectedEnd: plan.Steps[0].End + Seconds(6)));
        _ = keeper.Look(Seconds(2));

        Assert.True(keeper.NeedsPlan(Seconds(3)));
    }

    [Fact]
    public void A_late_step_that_moves_no_other_step_changes_nothing()
    {
        (PlanKeeper keeper, Plan plan) = Start(RunWith(parts: 1));
        foreach (PlannedStep step in plan.Steps.SkipLast(1))
        {
            _ = Do(keeper, step, step.End);
        }

        keeper.Start(plan.Steps[^1], plan.Steps[^1].Start);
        TimeSpan late = plan.Steps[^1].End + Seconds(30);

        _ = keeper.Look(late);

        Assert.False(keeper.NeedsPlan(late + _moment));
    }

    [Fact]
    public async Task A_part_that_arrives_gets_into_the_plan()
    {
        (PlanKeeper keeper, Plan plan) = Start(WithArrival(RunWith(parts: 2), "B2", Seconds(30)));
        Assert.DoesNotContain(plan.Steps, step => step.Part == "B2");

        Assert.True(keeper.Look(TimeSpan.Zero) <= Seconds(30));
        _ = Do(keeper, plan.Steps[0], Seconds(17));
        _ = keeper.Look(Seconds(30));
        Plan next = await MakePlanAsync(keeper, Seconds(30) + _moment);

        Assert.Equal("The part B2 arrived.", next.Reason);
        Assert.Equal(3, next.Steps.Count(step => step.Part == "B2"));
        Assert.Equal(
            new PartArrived(Seconds(30), "B2"), Assert.Single(_recorder.Events.OfType<PartArrived>()));
    }

    /// <summary>The reasons at the same time cause only one new plan.</summary>
    [Fact]
    public async Task A_rejected_part_goes_to_the_reject_place_and_waits_for_the_new_plan()
    {
        (PlanKeeper keeper, Plan plan) = Start(WithArrival(RunWith(parts: 3), "B3", Seconds(17)));
        _ = Do(keeper, plan.Steps[0], Seconds(17));
        PlannedStep process = plan.Steps[1];
        keeper.Start(process, Seconds(17));
        keeper.End(
            process, new OrderReport(OrderState.Done, Result: PartResult.Rejected), process.End);
        _ = keeper.Look(process.End);

        Assert.False(keeper.CanStart(plan.Steps.First(step => step is MoveStep && step.Part == "B1")));
        Assert.True(keeper.CanStart(plan.Steps.First(step => step.Part == "B2")));
        Plan next = await MakePlanAsync(keeper, process.End + _moment);

        Assert.Equal("The part B1 is rejected. The part B3 arrived.", next.Reason);
        MoveStep move = Assert.IsType<MoveStep>(Assert.Single(next.Steps, step => step.Part == "B1"));
        Assert.StartsWith("reject-", move.To, StringComparison.Ordinal);
        Assert.True(keeper.CanStart(move));
        Assert.Equal(
            new PartRejected(process.End, "B1", "The device inspection-1 rejected it."),
            Assert.Single(_recorder.Events.OfType<PartRejected>()));
    }

    [Fact]
    public async Task A_part_that_waited_too_long_for_the_next_process_is_rejected()
    {
        RunFile run = RunWith(parts: 1, stepsPerPart: 2);
        (PlanKeeper keeper, Plan plan) = Start(run with
        {
            TimeLimits = [new TimeLimit("inspection", "inspection", Seconds(10), Seconds(40))],
        });
        _ = Do(keeper, plan.Steps[0], Seconds(17));
        PlannedStep first = Do(keeper, plan.Steps[1], plan.Steps[1].End);
        TimeSpan latest = first.End + Seconds(40);

        _ = keeper.Look(latest);
        Assert.Empty(_recorder.Events.OfType<PartRejected>());
        _ = keeper.Look(latest + _moment);

        Plan next = await MakePlanAsync(keeper, latest + (2 * _moment));
        Assert.Equal("The part B1 is rejected.", next.Reason);
        Assert.Equal("reject-1", Assert.IsType<MoveStep>(Assert.Single(next.Steps)).To);
        Assert.Equal(
            "It waited too long between inspection and inspection.",
            Assert.Single(_recorder.Events.OfType<PartRejected>()).Reason);
    }

    [Fact]
    public async Task A_rejected_part_without_a_free_reject_place_ends_the_run()
    {
        (PlanKeeper keeper, Plan plan) = Start(RunWith(parts: 2, rejectPlaces: 0));
        RejectFirstPart(keeper, plan);

        PlanChange change = await keeper.MakePlanAsync(Cancellation);

        Assert.Equal(
            new PlanChange.NotPossible("There is no free reject place for the part B1."), change);
    }

    [Fact]
    public async Task A_rejected_part_without_a_free_reject_place_ends_the_run_also_when_other_parts_are_there()
    {
        (PlanKeeper keeper, Plan plan) = Start(RunWith(parts: 2, rejectPlaces: 1));
        RejectFirstPart(keeper, plan);
        Plan next = await MakePlanAsync(keeper, _clock.Now);
        MoveStep move = Assert.IsType<MoveStep>(next.Steps.First(step => step.Part == "B1"));
        Assert.Equal("reject-1", move.To);
        foreach (PlannedStep step in next.Steps.TakeWhile(step => step is not ProcessStep))
        {
            _ = Do(keeper, step, step.End);
        }

        PlannedStep process = next.Steps.First(step => step is ProcessStep);
        keeper.Start(process, process.Start);
        keeper.End(
            process, new OrderReport(OrderState.Done, Result: PartResult.Rejected), process.End);
        _ = keeper.Look(process.End);
        _clock.AdvanceTo(process.End + _moment);

        Assert.Equal(
            new PlanChange.NotPossible("There is no free reject place for the part B2."),
            await keeper.MakePlanAsync(Cancellation));
    }

    [Fact]
    public async Task A_run_is_not_complete_before_all_parts_arrived_and_have_a_plan()
    {
        (PlanKeeper keeper, Plan plan) = Start(WithArrival(RunWith(parts: 2), "B2", Seconds(30)));
        Assert.False(keeper.IsComplete);

        _ = Do(keeper, plan.Steps[0], Seconds(17));
        _ = keeper.Look(Seconds(30));
        Assert.False(keeper.IsComplete);
        _ = await MakePlanAsync(keeper, Seconds(30) + _moment);

        Assert.True(keeper.IsComplete);
    }

    [Fact]
    public async Task A_run_waits_for_a_spare_part_only_after_somebody_released_it()
    {
        (PlanKeeper keeper, Plan plan) = Start(Example.WithSpareParts(RunWith(parts: 2), "B2"));
        Assert.DoesNotContain(plan.Steps, step => step.Part == "B2");
        Assert.True(keeper.IsComplete);
        _ = Do(keeper, plan.Steps[0], Seconds(17));

        keeper.Arrive("B2", Seconds(30));

        Assert.False(keeper.IsComplete);
        Assert.Equal(Seconds(30) + _moment, keeper.Look(Seconds(30)));
        Plan next = await MakePlanAsync(keeper, Seconds(30) + _moment);
        Assert.Equal("The part B2 arrived.", next.Reason);
        Assert.Equal(3, next.Steps.Count(step => step.Part == "B2"));
        Assert.True(keeper.IsComplete);
        Assert.Equal(
            new PartArrived(Seconds(30), "B2"), Assert.Single(_recorder.Events.OfType<PartArrived>()));
    }

    /// <summary>The pause is only for a search that would find the same problem again.</summary>
    [Fact]
    public async Task A_new_change_does_not_wait_for_the_end_of_the_pause_after_a_slow_search()
    {
        _clock.StandsStillForWork = false;
        (PlanKeeper keeper, Plan plan) =
            Start(WithArrival(RunWith(parts: 2), "B2", Seconds(1)), _endless);
        keeper.Start(plan.Steps[0], TimeSpan.Zero);
        _ = keeper.Look(Seconds(1));
        _clock.AdvanceTo(Seconds(1) + _moment);
        Task<PlanChange> search = keeper.MakePlanAsync(Cancellation);
        await _endless.Started.WaitAsync(Cancellation);
        _realTime.Advance(PlanKeeper.TimeForPlan);
        _ = await search;

        keeper.End(
            plan.Steps[0], new OrderReport(OrderState.Done, Result: PartResult.Rejected), Seconds(3));

        Assert.True(keeper.NeedsPlan(Seconds(3) + _moment));
    }

    /// <summary>A fast run waits for the plan, so it is always the same, also on a busy computer.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_a_run_that_does_not_wait_has_a_short_time_for_the_search(bool runWaits)
    {
        WatchedOptimizer optimizer = new();
        _clock.StandsStillForWork = runWaits;
        (PlanKeeper keeper, Plan plan) =
            Start(WithArrival(RunWith(parts: 2), "B2", Seconds(1)), optimizer);
        keeper.Start(plan.Steps[0], TimeSpan.Zero);
        _ = keeper.Look(Seconds(1));

        _ = await MakePlanAsync(keeper, Seconds(1) + _moment);

        Assert.Equal(runWaits, optimizer.TimeLeft is null);
        Assert.True(runWaits || optimizer.TimeLeft < PlanKeeper.TimeForPlan);
    }

    /// <summary>The devices continue during the search, so nobody can wait for a slow one.</summary>
    [Fact]
    public async Task The_old_plan_continues_when_the_search_needs_more_than_2_seconds()
    {
        _clock.StandsStillForWork = false;
        (PlanKeeper keeper, _) =
            Start(WithArrival(RunWith(parts: 2), "B2", Seconds(1)), _endless);
        _ = keeper.Look(Seconds(1));
        _clock.AdvanceTo(Seconds(1) + _moment);

        Task<PlanChange> search = keeper.MakePlanAsync(Cancellation);
        await _endless.Started.WaitAsync(Cancellation);
        _realTime.Advance(Seconds(1.9));
        await Task.Delay(20, Cancellation);
        Assert.False(search.IsCompleted);
        _realTime.Advance(Seconds(0.1));

        Assert.Equal(new PlanChange.Same(), await search);
        Assert.Equal(
            "The search needed more than 2 seconds.",
            Assert.Single(_recorder.Events.OfType<PlanMissed>()).Reason);
        // The new part still needs a plan.
        Assert.False(keeper.NeedsPlan(Seconds(11)));
        Assert.True(keeper.NeedsPlan(Seconds(12)));
    }

    [Fact]
    public async Task Each_change_without_a_new_plan_is_told_but_not_each_search()
    {
        _clock.StandsStillForWork = false;
        (PlanKeeper keeper, _) =
            Start(WithArrival(Example.WithSpareParts(RunWith(parts: 3), "B3"), "B2", Seconds(1)), _endless);
        _ = keeper.Look(Seconds(1));
        await SearchWithoutResultAsync();
        await SearchWithoutResultAsync();
        _ = Assert.Single(_recorder.Events.OfType<PlanMissed>());

        keeper.Arrive("B3", Seconds(20));
        await SearchWithoutResultAsync();

        Assert.Equal(2, _recorder.Events.OfType<PlanMissed>().Count());

        async Task SearchWithoutResultAsync()
        {
            Task<PlanChange> search = keeper.MakePlanAsync(Cancellation);
            while (!search.IsCompleted)
            {
                _realTime.Advance(PlanKeeper.TimeForPlan);
                await Task.Delay(1, Cancellation);
            }

            Assert.Equal(new PlanChange.Same(), await search);
        }
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static RunFile RunWith(int parts, int stepsPerPart = 1, int rejectPlaces = 6)
    {
        RunFile run = Example.Run(parts, places: parts, stepsPerPart);
        return run with
        {
            Places =
            [
                .. run.Places,
                .. Enumerable.Range(1, rejectPlaces).Select(
                    number => Example.Place($"reject-{number}", "inspection", PlaceType.Reject)),
            ],
        };
    }

    private static RunFile WithArrival(RunFile run, string part, TimeSpan arrival) => run with
    {
        Parts = [.. run.Parts.Select(
            other => other.Name == part ? other with { Arrival = arrival } : other)],
    };

    private (PlanKeeper Keeper, Plan Plan) Start(RunFile run, IScheduleOptimizer? optimizer = null)
    {
        Plan plan = new(1, "First plan", TimeSpan.Zero, Assert.IsType<PlanningResult.Found>(
            new Planner(new NoOptimizer()).MakePlan(run)).Best.Steps);
        PlanKeeper keeper = new(
            run,
            plan,
            new PlanUpdater(optimizer ?? new NoOptimizer(), PlanUpdater.StandardCost, _realTime),
            _clock,
            new RunEventPublisher([_recorder]),
            _realTime);
        return (keeper, plan);
    }

    private void RejectFirstPart(PlanKeeper keeper, Plan plan)
    {
        _ = Do(keeper, plan.Steps[0], Seconds(17));
        PlannedStep process = plan.Steps[1];
        keeper.Start(process, Seconds(17));
        keeper.End(
            process, new OrderReport(OrderState.Done, Result: PartResult.Rejected), process.End);
        _ = keeper.Look(process.End);
        _clock.AdvanceTo(process.End + _moment);
    }

    /// <summary>Does a step from its planned start until a time, and returns it with this end.</summary>
    private static PlannedStep Do(PlanKeeper keeper, PlannedStep step, TimeSpan end)
    {
        keeper.Start(step, step.Start);
        keeper.End(step, new OrderReport(OrderState.Done), end);
        return step with { End = end };
    }

    private async Task<Plan> MakePlanAsync(PlanKeeper keeper, TimeSpan now)
    {
        _clock.AdvanceTo(now);
        Assert.True(keeper.NeedsPlan(now));
        Plan plan = Assert.IsType<PlanChange.Changed>(await keeper.MakePlanAsync(Cancellation)).Plan;
        Assert.Equal(plan, _recorder.Events.OfType<PlanMade>().Last().Plan);
        return plan;
    }

    /// <summary>The planner uses tenths of a second.</summary>
    private static void AssertNear(TimeSpan expected, TimeSpan time) =>
        Assert.InRange(time, expected, expected + Seconds(0.2));

    private static TimeSpan Seconds(double seconds) => TimeSpan.FromSeconds(seconds);
}
