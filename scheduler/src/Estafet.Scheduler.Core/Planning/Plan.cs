namespace Estafet.Scheduler.Planning;

/// <summary>The start time and the device for each step. The steps are in the sequence of their start.</summary>
internal sealed record Plan(
    int Number, string Reason, TimeSpan MadeAt, IReadOnlyList<PlannedStep> Steps);

/// <summary>One movement of a part, one process on a machine, or one part of a transport.</summary>
internal abstract record PlannedStep(
    int Number, string Part, string Device, TimeSpan Start, TimeSpan End);

/// <summary>An arm moves a part between two places. An empty place is the vehicle that does the
/// transport of the part, because only the fleet manager knows the dock.</summary>
internal sealed record MoveStep(
    int Number, string Part, string Device, TimeSpan Start, TimeSpan End, string? From, string? To)
    : PlannedStep(Number, Part, Device, Start, End);

/// <summary>A machine does a program on a part.</summary>
internal sealed record ProcessStep(
    int Number, string Part, string Device, TimeSpan Start, TimeSpan End, int Program)
    : PlannedStep(Number, Part, Device, Start, End);

/// <summary>The fleet manager does one task of a transport between two areas.</summary>
internal sealed record TransportStep(
    int Number,
    string Part,
    string Device,
    TimeSpan Start,
    TimeSpan End,
    TransportTask Task,
    string StartArea,
    string EndArea)
    : PlannedStep(Number, Part, Device, Start, End);

/// <summary>The tasks of a transport, in their sequence. An arm loads the part after the first one,
/// and an arm unloads it after the second one.</summary>
internal enum TransportTask
{
    /// <summary>An empty vehicle comes to a dock in the start area.</summary>
    BringVehicle,

    /// <summary>The vehicle takes the part to a dock in the end area.</summary>
    Drive,

    /// <summary>The empty vehicle is free for the next transport.</summary>
    ReleaseVehicle,
}
