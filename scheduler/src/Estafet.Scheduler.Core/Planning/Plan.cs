namespace Estafet.Scheduler.Planning;

/// <summary>The start time and the device for each step. The steps are in the sequence of their start.</summary>
internal sealed record Plan(
    int Number, string Reason, TimeSpan MadeAt, IReadOnlyList<PlannedStep> Steps);

/// <summary>One movement of a part, one process on a machine, or one task of a transport.</summary>
internal abstract record PlannedStep(
    int Number, string Part, string Device, TimeSpan Start, TimeSpan End);

/// <summary>A device takes a part out of one place and puts it into a different one.</summary>
internal abstract record CarryStep(
    int Number, string Part, string Device, TimeSpan Start, TimeSpan End, string? From, string? To)
    : PlannedStep(Number, Part, Device, Start, End);

/// <summary>An arm moves a part between two places. An empty place is the vehicle that does the
/// transport of the part, because only the fleet manager knows the dock.</summary>
internal sealed record MoveStep(
    int Number, string Part, string Device, TimeSpan Start, TimeSpan End, string? From, string? To)
    : CarryStep(Number, Part, Device, Start, End, From, To);

/// <summary>A storage robot moves a part between a cell and a transfer place.</summary>
internal sealed record StorageStep(
    int Number,
    string Part,
    string Device,
    TimeSpan Start,
    TimeSpan End,
    string? From,
    string? To,
    StorageTask Task,
    int Row,
    int Column)
    : CarryStep(Number, Part, Device, Start, End, From, To);

/// <summary>The direction of a move of a storage robot.</summary>
internal enum StorageTask
{
    /// <summary>The part goes from the transfer place for incoming parts into the cell.</summary>
    Store,

    /// <summary>The part goes from the cell to the transfer place for outgoing parts.</summary>
    Retrieve,
}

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
