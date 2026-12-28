namespace Estafet.Scheduler.Plugins.StorageSoap;

/// <summary>The settings of a storage robot in the factory file.</summary>
internal sealed record StorageSoapSettings : IAskSettings
{
    /// <summary>The API has no events, so the plugin asks for the state after this time.</summary>
    public TimeSpan AskInterval { get; init; } = TimeSpan.FromSeconds(1);
}
