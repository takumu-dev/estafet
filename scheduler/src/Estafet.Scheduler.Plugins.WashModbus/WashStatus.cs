namespace Estafet.Scheduler.Plugins.WashModbus;

/// <summary>The input registers of the wash.</summary>
/// <param name="State">What the wash does.</param>
/// <param name="RemainingSeconds">The remaining time of the active order.</param>
/// <param name="Order">The number of the active or the last order, or 0.</param>
/// <param name="Refusal">Why the wash refused the last start.</param>
internal sealed record WashStatus(
    WashState State, ushort RemainingSeconds, uint Order, WashRefusal Refusal)
{
    /// <summary>The first input register.</summary>
    public const ushort Address = 0;

    /// <summary>The number of the input registers.</summary>
    public const byte Count = 5;

    /// <summary>Reads the registers.</summary>
    /// <param name="registers">All input registers.</param>
    public static WashStatus From(IReadOnlyList<ushort> registers) => new(
        (WashState)registers[0],
        registers[1],
        ((uint)registers[2] << 16) | registers[3],
        (WashRefusal)registers[4]);
}

/// <summary>The numbers in the register with the state.</summary>
internal enum WashState
{
    Ready = 0,
    Running = 1,
    Done = 2,
    Failed = 3,
}

/// <summary>The numbers in the register with the reason of a refusal.</summary>
internal enum WashRefusal
{
    None = 0,
    Busy = 1,
    NoPart = 2,
    UnknownProgram = 3,
}
