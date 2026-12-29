using Estafet.Scheduler.Plugins;

namespace Acme.Estafet;

/// <summary>The settings of a machine in the factory file. The name there is "ask_interval".</summary>
internal sealed record InspectionSettings : IAskSettings
{
    /// <summary>The API has no events, so the plugin asks for the state after this time.</summary>
    public TimeSpan AskInterval { get; init; } = TimeSpan.FromSeconds(1);
}
