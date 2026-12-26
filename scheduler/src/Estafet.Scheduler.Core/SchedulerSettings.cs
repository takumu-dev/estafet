namespace Estafet.Scheduler;

/// <summary>Where the program finds its files, and which clock it uses. Each value can be set on the
/// command line, for example with <c>--RunFile=run.json</c>.</summary>
internal sealed record SchedulerSettings
{
    public string RunFile { get; init; } = "/run/estafet/run.json";

    /// <summary>The folder for the saved runs.</summary>
    public string History { get; init; } = "/var/lib/estafet";

    /// <summary>The name of a clock. The start of the program has the list and the standard value.
    /// </summary>
    public string Clock { get; init; } = "";

    /// <summary>The Compose file tells Docker to look for this file.</summary>
    public string ReadyFile { get; init; } = "/tmp/ready";
}
