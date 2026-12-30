namespace Estafet.Scheduler;

/// <summary>Where the program finds its files, which clock it uses, and when it stops. Each value can be set on the
/// command line, for example with <c>--RunFile=run.json</c>.</summary>
internal sealed record SchedulerSettings
{
    public string RunFile { get; init; } = "/run/estafet/run.json";

    /// <summary>The folder with the plugins that are not built together with the scheduler. Each
    /// one has its own folder there.</summary>
    public string Plugins { get; init; } = "/opt/estafet-plugins";

    /// <summary>The folder for the saved runs.</summary>
    public string History { get; init; } = "/var/lib/estafet";

    /// <summary>The name of a clock. The start of the program has the list and the standard value.
    /// </summary>
    public string Clock { get; init; } = "";

    /// <summary>The file with the largest order number of all runs. It is necessary when a run can
    /// have more orders than seconds and the devices stay on after the run.</summary>
    public string OrderNumbers { get; init; } = "";

    /// <summary>Stops the program after the run. The exit code then says if all parts are complete. The
    /// run also ends when a device does not answer at the start.</summary>
    public bool StopAtEnd { get; init; }

    /// <summary>The Compose file tells Docker to look for this file.</summary>
    public string ReadyFile { get; init; } = "/tmp/ready";
}
