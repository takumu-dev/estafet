using System.Reflection;
using System.Text.Json;
using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Clocks.Simulated;
using Estafet.Scheduler.Plugins;
using Microsoft.Extensions.Configuration;

namespace Estafet.Scheduler.Tests;

/// <summary>The start program is the only one that knows the simulation.</summary>
public sealed class BuiltInClocksTests
{
    private static readonly AssemblyName[] _coreReferences =
        typeof(SchedulerProgram).Assembly.GetReferencedAssemblies();

    [Fact]
    public void People_can_select_a_simulated_or_a_real_clock()
    {
        Assert.Equal(["simulated", "real"], BuiltInClocks.All.Select(clock => clock.Name));
        Assert.Equal(
            [typeof(SimulatedClock), typeof(RealClock)],
            BuiltInClocks.All.Select(clock => Open(clock, []).GetType()));
    }

    [Fact]
    public void The_standard_clock_is_the_simulated_one()
    {
        using var settings = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "appsettings.json")));

        Assert.Equal("simulated", settings.RootElement.GetProperty("Clock").GetString());
    }

    [Fact]
    public void A_wrong_address_of_the_simulated_clock_gives_one_sentence()
    {
        Checked<IRunningClock> result = SimulatedClock.Option.Open(
            Settings(new() { ["ClockAddress"] = "world-clock" }), TimeProvider.System);

        Assert.Equal(
            "ClockAddress: The address \"world-clock\" does not have the form http://host:port.",
            Assert.IsType<Checked<IRunningClock>.NotValid>(result).Reason);
    }

    /// <summary>The core gets the devices and the clock from the start program. Thus it is the same
    /// for a simulated factory and for a real one.</summary>
    [Fact]
    public void The_core_uses_only_the_interface_for_devices_and_no_other_part_of_the_scheduler() =>
        Assert.Equal(
            [typeof(IDevicePlugin).Assembly.GetName().Name],
            _coreReferences.Select(reference => reference.Name).Where(
                name => name?.StartsWith("Estafet", StringComparison.Ordinal) == true));

    /// <summary>The world program and its clock have an API with gRPC. The code for such an API is
    /// inside the program that uses it, so only the library shows that it is there.</summary>
    [Fact]
    public void The_core_has_no_code_for_the_api_of_a_different_program() =>
        Assert.DoesNotContain(
            _coreReferences,
            reference => reference.Name?.StartsWith("Grpc", StringComparison.Ordinal) == true
                || reference.Name?.StartsWith("Google.Protobuf", StringComparison.Ordinal) == true);

    private static IRunningClock Open(ClockOption clock, Dictionary<string, string?> settings) =>
        Assert.IsType<Checked<IRunningClock>.Valid>(
            clock.Open(Settings(settings), TimeProvider.System)).Value;

    private static IConfiguration Settings(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
