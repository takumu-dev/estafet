using System.Reflection;
using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Plugins.Testing;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

/// <summary>The start program is the only one that knows the plugins.</summary>
public sealed class BuiltInPluginsTests
{
    private static readonly string _example = Path.Combine(AppContext.BaseDirectory, "example.json");
    private static readonly AssemblyName _interface = typeof(IDevicePlugin).Assembly.GetName();

    [Theory]
    [InlineData("example.json", "arm-2, inspection-1")]
    [InlineData("example-with-vehicles.json", "arm-2, inspection-1, cnc-1, fleet-1")]
    [InlineData("example-with-storage.json", "arm-2, inspection-1, storage-robot-1")]
    public async Task The_plugins_support_the_devices_in_the_examples(string file, string names)
    {
        RunFile run = Assert.IsType<Checked<RunFile>.Valid>(
            RunFileReader.Read(Path.Combine(AppContext.BaseDirectory, file))).Value;
        // This plugin has its own tests, because it needs ROS 2 on the computer.
        run = run with { Arms = [.. run.Arms.Where(arm => arm.Plugin != "brontavel")] };
        DeviceConnections connections = new(
            BuiltInPlugins.All, new PluginServices(new JumpingClock(), TimeProvider.System));

        Checked<DeviceSet> result = await connections.ConnectAsync(run);

        await using DeviceSet devices = Assert.IsType<Checked<DeviceSet>.Valid>(result).Value;
        Assert.Equal(names, string.Join(", ", devices.All.Select(device => device.Name)));
    }

    [Fact]
    public async Task An_unknown_plugin_stops_the_start_with_one_sentence()
    {
        string path = Path.GetTempFileName();
        TextWriter before = Console.Error;
        await using StringWriter errors = new();
        try
        {
            string text = await File.ReadAllTextAsync(
                _example, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(
                path,
                text.Replace("\"ostrimek\"", "\"magic\"", StringComparison.Ordinal),
                TestContext.Current.CancellationToken);
            Console.SetError(errors);

            int exitCode = await SchedulerProgram.RunAsync(
                [$"--RunFile={path}", "--Clock=real"],
                BuiltInPlugins.All,
                BuiltInClocks.All,
                TestContext.Current.CancellationToken);

            Assert.Equal(1, exitCode);
            Assert.Equal(
                "The run file is not valid: arm-2: There is no plugin magic for an arm, " +
                "only brontavel, grumholt, ostrimek.",
                errors.ToString().Trim());
        }
        finally
        {
            Console.SetError(before);
            File.Delete(path);
        }
    }

    /// <summary>The compiler writes this version into each plugin, so the scheduler can compare it.
    /// </summary>
    [Fact]
    public void Each_plugin_says_for_which_version_of_the_interface_it_was_built() =>
        Assert.All(BuiltInPlugins.All, plugin => Assert.Equal(
            _interface.Version,
            Assert.Single(
                plugin.GetType().Assembly.GetReferencedAssemblies(),
                reference => reference.Name == _interface.Name).Version));

    /// <summary>People see the vendor on the device, and thus know the plugin. A plugin for a full
    /// standard needs an exception here.</summary>
    [Fact]
    public void Each_plugin_has_the_name_of_the_vendor_of_all_its_products() =>
        Assert.All(BuiltInPlugins.All, plugin => Assert.Equal(
            [plugin.Name],
            Products(plugin).Select(product => product.Vendor).Distinct().Select(ToPluginName)));

    [Fact]
    public void A_plugin_uses_only_the_interface_and_the_common_rules_for_connections() =>
        Assert.All(BuiltInPlugins.All, plugin => Assert.Empty(
            plugin.GetType().Assembly.GetReferencedAssemblies()
                .Select(reference => reference.Name)
                .Where(name => name?.StartsWith("Estafet.Scheduler", StringComparison.Ordinal) == true)
                .Except(
                [
                    _interface.Name,
                    "Estafet.Scheduler.GrpcConnections",
                    "Estafet.Scheduler.RestConnections",
                    "Estafet.Scheduler.TcpConnections",
                ])));

    private static IEnumerable<DeviceProduct> Products(IDevicePlugin plugin) =>
    [
        .. (plugin as IArmPlugin)?.Arms ?? [],
        .. (plugin as IMachinePlugin)?.Machines ?? [],
        .. (plugin as IStorageRobotPlugin)?.StorageRobots ?? [],
        .. (plugin as IFleetManagerPlugin)?.FleetManagers ?? [],
    ];

#pragma warning disable CA1308 // The names in the factory file have small letters.
    private static string ToPluginName(string vendor) =>
        vendor.ToLowerInvariant().Replace(' ', '-');
#pragma warning restore CA1308
}
