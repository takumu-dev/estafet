namespace Estafet.Scheduler.Planning;

/// <summary>The start time and the device for each step. The steps are in the sequence of their start.</summary>
internal sealed record Plan(
    int Number, string Reason, TimeSpan MadeAt, IReadOnlyList<PlannedStep> Steps);

/// <summary>One movement of a part, or one process on a machine.</summary>
internal abstract record PlannedStep(
    int Number, string Part, string Device, TimeSpan Start, TimeSpan End);

/// <summary>An arm moves a part between two places.</summary>
internal sealed record MoveStep(
    int Number, string Part, string Device, TimeSpan Start, TimeSpan End, string From, string To)
    : PlannedStep(Number, Part, Device, Start, End);

/// <summary>A machine does a program on a part.</summary>
internal sealed record ProcessStep(
    int Number, string Part, string Device, TimeSpan Start, TimeSpan End, int Program)
    : PlannedStep(Number, Part, Device, Start, End);
