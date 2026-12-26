namespace Estafet.Scheduler;

/// <summary>Where the program finds its files and the clock. Each value can be set on the command
/// line, for example with <c>--RunFile=run.json</c>.</summary>
internal sealed record SchedulerSettings
{
    public string RunFile { get; init; } = "/run/estafet/run.json";

    /// <summary>The folder for the saved runs.</summary>
    public string History { get; init; } = "/var/lib/estafet";

    public Uri ClockAddress { get; init; } = new("http://world-clock:50052");

    /// <summary>The Compose file tells Docker to look for this file.</summary>
    public string ReadyFile { get; init; } = "/tmp/ready";
}
