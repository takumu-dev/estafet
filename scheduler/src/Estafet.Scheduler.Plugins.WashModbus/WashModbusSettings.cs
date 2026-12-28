namespace Estafet.Scheduler.Plugins.WashModbus;

/// <summary>The settings of a wash in the factory file.</summary>
internal sealed record WashModbusSettings : IAskSettings
{
    /// <summary>The wash sends no events, so the plugin reads the registers after this time.</summary>
    public TimeSpan AskInterval { get; init; } = TimeSpan.FromSeconds(1);
}
