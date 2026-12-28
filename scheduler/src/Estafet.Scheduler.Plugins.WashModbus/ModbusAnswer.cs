namespace Estafet.Scheduler.Plugins.WashModbus;

/// <summary>What came back after a Modbus request.</summary>
internal abstract record ModbusAnswer
{
    /// <summary>The device did what the request asked for.</summary>
    /// <param name="Registers">The registers that the request reads. A write has none.</param>
    public sealed record Received(IReadOnlyList<ushort> Registers) : ModbusAnswer;

    /// <summary>The device answered that it cannot do the request.</summary>
    /// <param name="Code">The exception code of Modbus.</param>
    public sealed record Refused(byte Code) : ModbusAnswer;

    /// <summary>There is no answer, or it does not have the correct form.</summary>
    /// <param name="Reason">What went wrong.</param>
    public sealed record Lost(string Reason) : ModbusAnswer;
}
