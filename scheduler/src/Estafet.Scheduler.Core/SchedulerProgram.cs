using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler;

/// <summary>The scheduler without its plugins. This is the only public type of the core.</summary>
public static class SchedulerProgram
{
    /// <summary>Does one run, and stops after a signal of the user.</summary>
    /// <param name="args">The settings, for example <c>--RunFile=run.json</c>.</param>
    /// <param name="plugins">The plugins that a factory can use.</param>
    /// <param name="cancellationToken">Stops the scheduler, as a signal of the user does.</param>
    /// <returns>The exit code. It is not 0 when the run file is not correct.</returns>
    public static async Task<int> RunAsync(
        string[] args,
        IReadOnlyList<IDevicePlugin> plugins,
        CancellationToken cancellationToken = default)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        SchedulerSettings settings = builder.Configuration.Get<SchedulerSettings>() ?? new();
        return RunFileReader.Read(settings.RunFile) switch
        {
            Checked<RunFile>.Valid(RunFile run) =>
                await RunAsync(builder, run, plugins, cancellationToken),
            Checked<RunFile>.NotValid(string reason) => await FailAsync(reason),
            _ => throw new InvalidOperationException("The result of the reader is unknown."),
        };
    }

    private static async Task<int> RunAsync(
        WebApplicationBuilder builder,
        RunFile run,
        IReadOnlyList<IDevicePlugin> plugins,
        CancellationToken cancellationToken)
    {
        RunClock clock = new();
        DeviceConnections connections = new(plugins, new PluginServices(clock, TimeProvider.System));
        switch (await connections.ConnectAsync(run))
        {
            case Checked<DeviceSet>.Valid(DeviceSet devices):
                await using (devices)
                {
                    SchedulerApp.AddModules(builder, run, clock, devices);
                    await using WebApplication app = SchedulerApp.Build(builder);
                    await app.RunAsync(cancellationToken);
                }

                return 0;
            case Checked<DeviceSet>.NotValid(string reason):
                return await FailAsync(reason);
            default:
                throw new InvalidOperationException("The result of the plugins is unknown.");
        }
    }

    private static async Task<int> FailAsync(string reason)
    {
        await Console.Error.WriteLineAsync($"The run file is not valid: {reason}");
        return 1;
    }
}
