namespace Estafet.Scheduler.Clocks;

/// <summary>Why a clock can show no more times. The run then ends with this error.</summary>
/// <param name="Reason">One sentence for people.</param>
/// <param name="Device">The device that is the reason, if the clock knows it.</param>
public sealed record ClockEnd(string Reason, string? Device = null);
