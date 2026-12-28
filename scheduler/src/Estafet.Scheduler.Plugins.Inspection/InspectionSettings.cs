namespace Estafet.Scheduler.Plugins.Inspection;

/// <summary>The settings of an inspection machine in the factory file.</summary>
internal sealed record InspectionSettings : IAskSettings
{
    /// <summary>The API has no events, so the plugin asks for the state after this time.</summary>
    public TimeSpan AskInterval { get; init; } = TimeSpan.FromSeconds(1);
}
