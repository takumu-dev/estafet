namespace Estafet.Scheduler.Plugins.ArmText;

/// <summary>The settings of an arm in the factory file.</summary>
internal sealed record ArmTextSettings : IAskSettings
{
    /// <summary>The API has no events, so the plugin asks for the state after this time.</summary>
    public TimeSpan AskInterval { get; init; } = TimeSpan.FromSeconds(1);
}
