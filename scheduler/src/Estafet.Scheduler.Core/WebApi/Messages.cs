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
    [property: GraphQLDescription(
        "Each time when the run needed a new plan and there was none, so the old one continued.")]
    IReadOnlyList<MissedPlanMessage> MissedPlans,
    [property: GraphQLDescription(
        "The steps of the active plan, and all steps that started before it, with what really happened.")]
    IReadOnlyList<StepMessage> Steps,
    [property: GraphQLDescription("How long a part can wait between two processes.")]
    IReadOnlyList<TimeLimitMessage> TimeLimits,
    IReadOnlyList<PartMessage> Parts,
    IReadOnlyList<DeviceMessage> Devices,
    [property: GraphQLDescription("The vehicles of the fleet manager. It is one of the devices.")]
    IReadOnlyList<VehicleMessage> Vehicles);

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
[GraphQLDescription(
    "The first plan has all steps. Each later one replaces the steps that did not start before it.")]
public sealed record PlanMessage(
    int Number,
    [property: GraphQLDescription("Why the scheduler made this plan.")] string Reason,
    double MadeAt,
    IReadOnlyList<PlannedStepMessage> Steps);

[GraphQLName("MissedPlan")]
public sealed record MissedPlanMessage(
    double Time, [property: GraphQLDescription("Why there was no new plan.")] string Reason);

[GraphQLName("PlannedStep")]
public sealed record PlannedStepMessage(
    int Number,
    string Part,
    string Device,
    StepTask Task,
    [property: GraphQLDescription("The start of a movement. It is null for a vehicle.")]
    string? From,
    [property: GraphQLDescription("The end of a movement. It is null for a vehicle.")]
    string? To,
    [property: GraphQLDescription("The program of a process.")] int? Program,
    [property: GraphQLDescription("Where a transport starts.")] string? StartArea,
    [property: GraphQLDescription("Where a transport ends.")] string? EndArea,
    double Start,
    double End);

public enum StepTask
{
    [Description("An arm moves the part from one place to another, or to or from a vehicle.")]
    Move,
    [Description("A machine does a program on the part.")]
    Process,
    [Description("A storage robot moves the part from the transfer place into a cell of the rack.")]
    Store,
    [Description("A storage robot moves the part from a cell of the rack to the transfer place.")]
    Retrieve,
    [Description("An empty vehicle comes to a dock in the start area of a transport.")]
    BringVehicle,
    [Description("The vehicle takes the part to a dock in the end area.")]
    Drive,
    [Description("The empty vehicle is free for the next transport.")]
    ReleaseVehicle,
}

[GraphQLName("Step")]
public sealed record StepMessage(
    [property: GraphQLDescription("What the plan says about this step.")] PlannedStepMessage Planned,
    [property: GraphQLDescription("The number of the plan that made this step.")] int Plan,
    StepState State,
    double? StartedAt,
    double? EndedAt,
    [property: GraphQLDescription("Why the step failed.")] string? Failure,
    [property: GraphQLDescription("When the device expects the end of an active step, if it knows it.")]
    double? ExpectedEnd = null,
    [property: GraphQLDescription("The vehicle that does the step of a transport.")]
    string? Vehicle = null);

public enum StepState
{
    Planned,
    Running,
    Done,
    Failed,
}

[GraphQLName("TimeLimit")]
[GraphQLDescription(
    "The time starts at the end of a process and ends at the start of the next process of the part.")]
public sealed record TimeLimitMessage(
    [property: GraphQLDescription("The type of the machine of the first process.")] string After,
    [property: GraphQLDescription("The type of the machine of the next process.")] string Before,
    [property: GraphQLDescription("The scheduler keeps this time when it is possible, in seconds.")]
    double Planned,
    [property: GraphQLDescription("After this time, in seconds, the part is rejected.")]
    double Maximum);

[GraphQLName("Part")]
public sealed record PartMessage(
    string Name,
    string Type,
    PartProgress State,
    [property: GraphQLDescription("Why and when the part was rejected. It is null for all other parts.")]
    RejectionMessage? Rejection,
    [property: GraphQLDescription("The place of the part, or the robot or vehicle that moves it.")] string Place);

[GraphQLName("Rejection")]
public sealed record RejectionMessage(double Time, string Reason);

[GraphQLName("PartState")]
public enum PartProgress
{
    [Description("Nobody released this spare part, so it is in no plan.")]
    Spare,
    [Description("The part arrives later, so it is in no plan.")]
    Expected,
    [Description("The part is on its route.")]
    InProcess,
    [Description("The part did all steps of its route.")]
    Complete,
    [Description("The part is not good. It goes to the reject place, or it is there.")]
    Rejected,
}

[GraphQLName("ReleaseResult")]
[GraphQLDescription("The released part, or the reason why no part was released.")]
public sealed record ReleaseMessage(string? Part, string? Refusal);

[GraphQLName("Device")]
public sealed record DeviceMessage(
    string Name,
    [property: GraphQLDescription("The type of a machine. It is null for all other devices.")]
    string? MachineType,
    [property: GraphQLDescription("The company that makes the device.")] string Vendor,
    string Model,
    DeviceState State);

[GraphQLName("Vehicle")]
public sealed record VehicleMessage(
    string Name,
    [property: GraphQLDescription("The company that makes the vehicle.")] string Vendor,
    string Model,
    DeviceState State,
    [property: GraphQLDescription("The dock where the vehicle is, or where it goes now.")]
    string Place,
    [property: GraphQLDescription("The part of the transport that the vehicle does.")] string? Part,
    [property: GraphQLDescription("When the vehicle will be at the dock. Only one that drives has it, or one that stopped on the way.")]
    double? ExpectedArrival);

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
    [property: GraphQLDescription("The number of the step that started, changed or ended.")] int? Step = null);

public enum RunEventKind
{
    [Description("The first event of each subscription. Read the run after it to miss no event.")]
    Connected,
    DeviceReady,
    NewPlan,
    RunStarted,
    [Description("A new part arrived during the run.")]
    PartArrived,
    [Description("A part is not good, so it goes to the reject place.")]
    PartRejected,
    StepStarted,
    [Description("An active step has a vehicle or a different expected end.")]
    StepChanged,
    StepEnded,
    [Description("The run is done or stopped.")]
    RunEnded,
    [Description("The run ended with an error.")]
    Error,
}
