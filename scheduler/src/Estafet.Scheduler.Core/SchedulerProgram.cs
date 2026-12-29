using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Devices.Installed;
using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler;

/// <summary>The scheduler without its plugins and its clocks. The start of the program gives them.
/// </summary>
public static class SchedulerProgram
{
    /// <summary>Does one run, and stops after a signal of the user.</summary>
    /// <param name="args">The settings, for example <c>--RunFile=run.json</c>.</param>
    /// <param name="plugins">The plugins that are built together with the scheduler. A factory can
    /// also use those in the folder of the setting <c>Plugins</c>.</param>
    /// <param name="clocks">The clocks that the setting <c>Clock</c> can select.</param>
    /// <param name="cancellationToken">Stops the scheduler, as a signal of the user does.</param>
    /// <returns>The exit code. It is not 0 when the run file or a setting is not correct, or when a run
    /// with the setting <c>StopAtEnd</c> is not complete.</returns>
    public static Task<int> RunAsync(
        string[] args,
        IReadOnlyList<IDevicePlugin> plugins,
        IReadOnlyList<ClockOption> clocks,
        CancellationToken cancellationToken = default) =>
        RunAsync(args, plugins, clocks, TimeProvider.System, cancellationToken);

    /// <summary>The same with a different time of the computer, for the tests.</summary>
    internal static async Task<int> RunAsync(
        string[] args,
        IReadOnlyList<IDevicePlugin> plugins,
        IReadOnlyList<ClockOption> clocks,
        TimeProvider realTime,
        CancellationToken cancellationToken)
    {
        // The settings file and the web page are beside the program, and not in the folder where the
        // user starts it.
        WebApplicationBuilder builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
        SchedulerSettings settings = builder.Configuration.Get<SchedulerSettings>() ?? new();
        switch (RunFileReader.Read(settings.RunFile))
        {
            case Checked<RunFile>.NotValid(string reason):
                return await FailAsync($"The run file is not valid: {reason}");
            case Checked<RunFile>.Valid(RunFile run):
                return (
                    new PluginFolder(settings.Plugins).Load(
                        run.Devices.Select(device => device.Plugin), plugins),
                    SelectClock(settings.Clock, clocks, builder.Configuration, realTime),
                    OrderNumbers.Open(settings.OrderNumbers, realTime)) switch
                {
                    (Checked<IReadOnlyList<IDevicePlugin>>.Valid(var installed),
                        Checked<IRunningClock>.Valid(IRunningClock clock),
                        Checked<OrderNumbers>.Valid(OrderNumbers numbers)) => await RunAsync(
                            builder, run, [.. plugins, .. installed], clock, numbers, realTime,
                            cancellationToken),
                    (Checked<IReadOnlyList<IDevicePlugin>>.NotValid(string reason), _, _) =>
                        await FailAsync(reason),
                    (_, Checked<IRunningClock>.NotValid(string reason), _) =>
                        await FailAsync($"The settings are not valid: {reason}"),
                    (_, _, Checked<OrderNumbers>.NotValid(string reason)) =>
                        await FailAsync($"The settings are not valid: OrderNumbers: {reason}"),
                    _ => throw new InvalidOperationException("The result of the settings is unknown."),
                };
            default:
                throw new InvalidOperationException("The result of the reader is unknown.");
        }
    }

    private static Checked<IRunningClock> SelectClock(
        string name,
        IReadOnlyList<ClockOption> clocks,
        IConfiguration settings,
        TimeProvider realTime) =>
        clocks.SingleOrDefault(clock => clock.Name == name) is ClockOption option
            ? option.Open(settings, realTime)
            : new Checked<IRunningClock>.NotValid(
                $"There is no clock \"{name}\", only "
                + $"{string.Join(", ", clocks.Select(clock => clock.Name))}.");

    private static async Task<int> RunAsync(
        WebApplicationBuilder builder,
        RunFile run,
        IReadOnlyList<IDevicePlugin> plugins,
        IRunningClock clock,
        OrderNumbers numbers,
        TimeProvider realTime,
        CancellationToken cancellationToken)
    {
        DeviceConnections connections = new(plugins, new PluginServices(clock, realTime));
        switch (await connections.ConnectAsync(run))
        {
            case Checked<DeviceSet>.Valid(DeviceSet devices):
                await using (devices)
                {
                    SchedulerApp.AddModules(builder, run, clock, realTime, devices, numbers);
                    await using WebApplication app = SchedulerApp.Build(builder);
                    StopAtEnd? end = app.Services.GetService<StopAtEnd>();
                    await app.RunAsync(cancellationToken);
                    return end?.ExitCode ?? 0;
                }
            case Checked<DeviceSet>.NotValid(string reason):
                return await FailAsync($"The run file is not valid: {reason}");
            default:
                throw new InvalidOperationException("The result of the plugins is unknown.");
        }
    }

    private static async Task<int> FailAsync(string message)
    {
        await Console.Error.WriteLineAsync(message);
        return 1;
    }
}
