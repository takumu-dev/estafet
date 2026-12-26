using System.ComponentModel;

namespace Estafet.Scheduler.WebApi;


[GraphQLName("Run")]
[GraphQLDescription("One run of the factory. All times are in seconds on the clock of the run.")]
public sealed record RunMessage(
    string Name,
    string Version,
    string Factory,
    string Scenario,
    RunState State,
    [property: GraphQLDescription("The clock of the run now.")] double Time,
    double? StartedAt,
    double? EndedAt,
    [property: GraphQLDescription("Why the run failed.")] RunErrorMessage? Error,
    [property: GraphQLDescription("All plans of the run. The last one is active.")]
    IReadOnlyList<PlanMessage> Plans,
    [property: GraphQLDescription("The steps of the active plan, with what really happened.")]
    IReadOnlyList<StepMessage> Steps,
    IReadOnlyList<PartMessage> Parts,
    IReadOnlyList<DeviceMessage> Devices);

public enum RunState
{
    [Description("Not all devices are ready.")]
    Waiting,
    Running,
    Done,
    [Description("A device or a program had a problem. The run has an error.")]
    Failed,
    [Description("Somebody stopped the scheduler before the run was complete.")]
    Stopped,
}

[GraphQLName("RunError")]
public sealed record RunErrorMessage(
    [property: GraphQLDescription("The device with the problem, if it is known.")] string? Device,
    string Reason);

[GraphQLName("Plan")]
public sealed record PlanMessage(
    int Number,
    [property: GraphQLDescription("Why the scheduler made this plan.")] string Reason,
    double MadeAt,
    IReadOnlyList<PlannedStepMessage> Steps);

[GraphQLName("PlannedStep")]
public sealed record PlannedStepMessage(
    int Number,
    string Part,
    string Device,
    [property: GraphQLDescription("The start of a movement. A process has no such place.")]
    string? From,
    [property: GraphQLDescription("The end of a movement. A process has no such place.")]
    string? To,
    [property: GraphQLDescription("The program of a process. A movement has no program.")]
    int? Program,
    double Start,
    double End);

[GraphQLName("Step")]
public sealed record StepMessage(
    [property: GraphQLDescription("What the plan says about this step.")] PlannedStepMessage Planned,
    StepState State,
    double? StartedAt,
    double? EndedAt,
    [property: GraphQLDescription("Why the step failed.")] string? Failure);

public enum StepState
{
    Planned,
    Running,
    Done,
    Failed,
}

[GraphQLName("Part")]
public sealed record PartMessage(
    string Name,
    string Type,
    [property: GraphQLDescription("The place of the part, or the arm that moves it.")] string Place);

[GraphQLName("Device")]
public sealed record DeviceMessage(
    string Name,
    [property: GraphQLDescription("The company that makes the device.")] string Vendor,
    string Model,
    DeviceState State);

public enum DeviceState
{
    [Description("The program of the device did not answer until now.")]
    Connecting,
    Ready,
    [Description("The device does an order.")]
    Busy,
}

[GraphQLName("RunEvent")]
[GraphQLDescription("Something changed. Read the run to get the new state.")]
public sealed record RunEventMessage(
    RunEventKind Kind,
    double Time,
    [property: GraphQLDescription("The number of the step that started or ended.")] int? Step = null);

public enum RunEventKind
{
    [Description("The first event of each subscription. Read the run after it to miss no event.")]
    Connected,
    DeviceReady,
    NewPlan,
    RunStarted,
    StepStarted,
    StepEnded,
    [Description("The run is done or stopped.")]
    RunEnded,
    [Description("The run ended with an error.")]
    Error,
}
