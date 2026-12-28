using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Logs;

/// <summary>Writes the events of a run to the log. Each line about a step has its part.</summary>
internal sealed partial class RunLogger(ILogger<RunLogger> logger) : IRunObserver
{
    public void Observe(RunEvent runEvent)
    {
        switch (runEvent)
        {
            case DeviceReady(_, string device):
                LogDeviceReady(device);
                break;
            case DeviceSilent(_, string device, string address):
                LogDeviceSilent(device, address);
                break;
            case PlanMade planMade:
                LogPlanMade(planMade);
                break;
            case PlanMissed(_, string reason):
                LogPlanMissed(reason);
                break;
            case PartArrived(_, string part):
                LogPartArrived(part);
                break;
            case PartRejected(_, string part, string reason):
                LogPartRejected(part, reason);
                break;
            case StepStarted(_, int order, PlannedStep step):
                LogStepStarted(step.Part, order, step.Number, step.Device);
                break;
            case StepEnded(_, int order, PlannedStep step, { State: OrderState.Done }):
                LogStepDone(step.Part, order, step.Number, step.Device);
                break;
            case StepEnded(_, int order, PlannedStep step, OrderReport report):
                LogStepFailed(step.Part, order, step.Number, step.Device, report.Failure);
                break;
            case RunEnded(_, RunOutcome.Failed failed):
                LogRunFailed(failed.Device ?? "scheduler", failed.Reason);
                break;
            case RunEnded(TimeSpan time, RunOutcome.Done):
                LogRunDone(time.TotalSeconds);
                break;
            case RunEnded:
                LogRunStopped();
                break;
            default:
                break;
        }
    }

    private void LogPlanMade(PlanMade planMade)
    {
        (_, Plan plan, PlanQuality quality, PlanQuality? rule, string? error, bool stoppedByTime) =
            planMade;
        if (error is not null)
        {
            LogPlannerError(error);
        }

        LogPlan(plan.Number, plan.Steps.Count, plan.Reason);
        LogQuality("The plan", quality.TotalTime.TotalSeconds, quality.Late, quality.Rejected);
        if (rule is not null)
        {
            LogQuality("The simple rule", rule.TotalTime.TotalSeconds, rule.Late, rule.Rejected);
        }

        if (stoppedByTime)
        {
            LogStoppedByTime(plan.Number);
        }
    }

    [LoggerMessage(LogLevel.Information, "The device {Device} is ready.")]
    private partial void LogDeviceReady(string device);

    [LoggerMessage(
        LogLevel.Warning,
        "The device {Device} does not answer yet. Its address in the factory file is {Address}.")]
    private partial void LogDeviceSilent(string device, string address);

    [LoggerMessage(LogLevel.Information, "Plan {Plan} has {Count} steps. The reason: {Reason}")]
    private partial void LogPlan(int plan, int count, string reason);

    [LoggerMessage(
        LogLevel.Warning,
        "The time stopped the search for plan {Plan}, because the computer is slow. The same run can get "
        + "a different plan the next time.")]
    private partial void LogStoppedByTime(int plan);

    [LoggerMessage(LogLevel.Warning, "There is no new plan, so the old one continues: {Reason}")]
    private partial void LogPlanMissed(string reason);

    [LoggerMessage(LogLevel.Information, "The part {Part} arrived.")]
    private partial void LogPartArrived(string part);

    [LoggerMessage(LogLevel.Warning, "The part {Part} goes to the reject place: {Reason}")]
    private partial void LogPartRejected(string part, string reason);

    [LoggerMessage(
        LogLevel.Information,
        "{Name} needs {Seconds:0.0} seconds, with {Late} late processes and {Rejected} rejected parts.")]
    private partial void LogQuality(string name, double seconds, int late, int rejected);

    [LoggerMessage(
        LogLevel.Error,
        "The planner made a plan with an error, and the run uses a different one: {Reason}")]
    private partial void LogPlannerError(string reason);

    [LoggerMessage(
        LogLevel.Information, "Step {Step} of part {Part} started on {Device} with order {Order}.")]
    private partial void LogStepStarted(string part, int order, int step, string device);

    [LoggerMessage(
        LogLevel.Information, "Step {Step} of part {Part} is done on {Device} with order {Order}.")]
    private partial void LogStepDone(string part, int order, int step, string device);

    [LoggerMessage(
        LogLevel.Error,
        "Step {Step} of part {Part} failed on {Device} with order {Order}: {Failure}")]
    private partial void LogStepFailed(
        string part, int order, int step, string device, string? failure);

    [LoggerMessage(LogLevel.Error, "The run failed. {Device}: {Reason}")]
    private partial void LogRunFailed(string device, string reason);

    [LoggerMessage(LogLevel.Information, "The run is done at {Time:0.0} seconds.")]
    private partial void LogRunDone(double time);

    [LoggerMessage(LogLevel.Warning, "The run stopped before its end.")]
    private partial void LogRunStopped();
}
