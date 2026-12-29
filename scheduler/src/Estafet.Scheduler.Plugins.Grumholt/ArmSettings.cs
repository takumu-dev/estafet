namespace Estafet.Scheduler.Plugins.Grumholt;

/// <summary>The settings of an arm in the factory file.</summary>
internal sealed record ArmSettings : IAskSettings
{
    /// <summary>The API has no events, so the plugin asks for the state after this time.</summary>
    public TimeSpan AskInterval { get; init; } = TimeSpan.FromSeconds(1);
}
