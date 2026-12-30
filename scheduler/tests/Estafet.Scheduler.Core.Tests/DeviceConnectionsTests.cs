using System.Text.Json;
using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Plugins.Testing;
using Estafet.Scheduler.Runs;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

public sealed class DeviceConnectionsTests
{
    private readonly JumpingClock _clock = new();
    private readonly FakeArmPlugin _arms = new();
    private readonly FakeMachinePlugin _machines = new();
    private readonly FakeStoragePlugin _storages = new();
    private readonly FakeFleetPlugin _fleets = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_device_comes_from_the_plugin_in_the_factory_file()
    {
        await using DeviceSet devices = await ConnectAsync(Example.Run());

        Assert.Same(Assert.Single(_arms.Devices), devices.Arms["arm-2"]);
        Assert.Same(Assert.Single(_machines.Devices), devices.Machines["inspection-1"]);
    }

    [Fact]
    public async Task The_fleet_manager_is_also_a_device_with_a_plugin()
    {
        await using DeviceSet devices = await ConnectAsync(Example.RunInTwoAreas());

        Assert.Same(Assert.Single(_fleets.Devices), devices.FleetManagers["fleet-1"]);
        Assert.Contains(devices.FleetManagers["fleet-1"], devices.All);
    }

    [Fact]
    public async Task A_storage_robot_is_a_device_with_its_own_kind_of_plugin()
    {
        RunFile run = Example.RunWithStorage(Example.Run(), 1, 2, "inspection");

        await using DeviceSet devices = await ConnectAsync(run);

        Assert.Same(
            Assert.Single(_storages.Devices), devices.StorageRobots["robot-inspection"]);
        Assert.Contains(devices.StorageRobots["robot-inspection"], devices.All);
        Assert.Equal(
            "robot-inspection: There is no plugin test-arm for a storage robot, only test-storage.",
            await FailAsync(run with
            {
                StorageRobots = [run.StorageRobots[0] with { Plugin = "test-arm" }],
            }));
    }

    [Fact]
    public async Task The_plugin_gets_the_address_and_the_settings_without_a_change()
    {
        RunFile run = Example.Run();
        run = run with
        {
            Machines =
            [
                run.Machines[0] with
                {
                    Model = "Eye 1 Pro",
                    Address = "/dev/ttyUSB0 at 9600",
                    Settings = JsonDocument.Parse("""{"color": "blue"}""").RootElement,
                },
            ],
        };

        await using DeviceSet devices = await ConnectAsync(run);

        DeviceEntry entry = Assert.Single(_machines.Entries);
        Assert.Equal(
            ("inspection-1", new DeviceProduct("Acme", "Eye 1 Pro"), "/dev/ttyUSB0 at 9600"),
            (entry.Name, entry.Product, entry.Address));
        Assert.Equal("""{"color": "blue"}""", entry.Settings.GetRawText());
    }

    [Fact]
    public async Task A_new_machine_type_needs_only_a_plugin()
    {
        FakeMachinePlugin washers = new("test-washer", model: "Wash 1");
        RunFile run = Example.Run();
        run = run with
        {
            Machines =
            [
                run.Machines[0] with
                {
                    Type = "washing", Plugin = "test-washer", Model = "Wash 1",
                },
            ],
            Programs = [new ProcessProgram("washing", 4, TimeSpan.FromSeconds(60))],
            Parts = [run.Parts[0] with { Steps = [new RouteStep("washing", 4)] }],
        };
        await using DeviceSet devices = await ConnectAsync(run, washers);
        Plan plan = new(1, "First plan", TimeSpan.Zero, Assert.IsType<PlanningResult.Found>(
            new Planner(new NoOptimizer()).MakePlan(run)).Best.Steps);

        RunEnded end = await new Executor(
                devices,
                new WatchedClock(_clock),
                Example.OrderNumbers(),
                new RunEventPublisher([]),
                new FakePlanKeeper(),
                new SpareParts(run),
                Example.NoStepLimits())
            .ExecuteAsync(plan, Cancellation, Cancellation);

        Assert.IsType<RunOutcome.Done>(end.Outcome);
        Assert.Equal(
            new ProcessOrder(2, "B1", 4), Assert.Single(Assert.Single(washers.Devices).Orders));
    }

    [Fact]
    public async Task An_unknown_plugin_is_refused_with_the_names_of_the_correct_ones()
    {
        RunFile run = Example.Run();

        string reason = await FailAsync(
            run with { Arms = [run.Arms[0] with { Plugin = "magic" }] });

        Assert.Equal(
            "arm-2: There is no plugin magic for an arm, only test-arm.",
            reason);
    }

    [Fact]
    public async Task An_arm_cannot_use_the_plugin_of_a_machine()
    {
        RunFile run = Example.Run();

        string reason = await FailAsync(
            run with { Arms = [run.Arms[0] with { Plugin = "test-machine" }] });

        Assert.Equal(
            "arm-2: There is no plugin test-machine for an arm, only test-arm.",
            reason);
    }

    [Theory]
    [InlineData("Acme", "Eye 9")]
    [InlineData("Other", "Eye 1")]
    public async Task A_product_that_the_plugin_does_not_know_is_refused(
        string vendor, string model)
    {
        RunFile run = Example.Run();

        string reason = await FailAsync(
            run with { Machines = [run.Machines[0] with { Vendor = vendor, Model = model }] });

        Assert.Equal(
            $"inspection-1: The plugin test-machine does not support the product {vendor} {model} "
            + "as a machine, only Acme Eye 1, Acme Eye 1 Pro.",
            reason);
        Assert.Empty(_machines.Entries);
    }

    [Fact]
    public async Task One_plugin_can_support_an_arm_and_a_machine_of_the_same_vendor()
    {
        FakeVendorPlugin acme = new();

        await using DeviceSet devices =
            await ConnectAsync(RunWithOneVendor("Arm 1", "Eye 1"), acme);

        Assert.Equal(
            [devices.Arms["arm-2"], devices.Machines["inspection-1"]],
            acme.Devices.Cast<IDevice>());
    }

    [Theory]
    [InlineData("Arm 1", "Arm 1", "inspection-1: The plugin acme does not support the product "
        + "Acme Arm 1 as a machine, only Acme Eye 1.")]
    [InlineData("Eye 1", "Eye 1", "arm-2: The plugin acme does not support the product Acme Eye 1 "
        + "as an arm, only Acme Arm 1, Acme Arm 1 Pro.")]
    public async Task A_product_of_a_different_kind_is_refused_also_if_the_plugin_supports_it(
        string arm, string machine, string reason) =>
        Assert.Equal(
            reason, await FailAsync(RunWithOneVendor(arm, machine), new FakeVendorPlugin()));

    [Fact]
    public async Task The_user_sees_all_problems_at_one_time_and_all_connections_are_closed()
    {
        RunFile run = Example.Run();
        _machines.Problem = "The address is empty.";

        string reason = await FailAsync(
            run with { Arms = [run.Arms[0], run.Arms[0] with { Name = "arm-3", Plugin = "magic" }] });

        Assert.Equal(
            "arm-3: There is no plugin magic for an arm, only test-arm. "
            + "inspection-1: The address is empty.",
            reason);
        Assert.True(Assert.Single(_arms.Devices).IsClosed, "The connection to arm-2 is open.");
    }

    private static RunFile RunWithOneVendor(string arm, string machine)
    {
        RunFile run = Example.Run();
        return run with
        {
            Arms = [run.Arms[0] with { Plugin = "acme", Model = arm }],
            Machines = [run.Machines[0] with { Plugin = "acme", Model = machine }],
        };
    }

    private Task<Checked<DeviceSet>> TryAsync(RunFile run, params IDevicePlugin[] more) =>
        new DeviceConnections(
            [_arms, _machines, _storages, _fleets, .. more],
            new PluginServices(_clock, TimeProvider.System))
            .ConnectAsync(run);

    private async Task<DeviceSet> ConnectAsync(RunFile run, params IDevicePlugin[] more) =>
        Assert.IsType<Checked<DeviceSet>.Valid>(await TryAsync(run, more)).Value;

    private async Task<string> FailAsync(RunFile run, params IDevicePlugin[] more) =>
        Assert.IsType<Checked<DeviceSet>.NotValid>(await TryAsync(run, more)).Reason;
}
