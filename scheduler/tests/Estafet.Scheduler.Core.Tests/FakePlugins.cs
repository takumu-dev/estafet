using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Tests;

/// <summary>What the plugins of the tests have in common.</summary>
internal abstract class FakePlugin(string name, string vendor, string model) : IDevicePlugin
{
    public string Name => name;

    public IReadOnlyList<DeviceProduct> Products { get; } =
        [new(vendor, model), new(vendor, model + " Pro")];

    /// <summary>What the scheduler said about each device.</summary>
    public List<DeviceEntry> Entries { get; } = [];

    /// <summary>The devices that the plugin made.</summary>
    public List<FakeDevice> Devices { get; } = [];

    /// <summary>When this is not null, the plugin accepts no device.</summary>
    public string? Problem { get; set; }

    /// <summary>The device stays on between two runs, so it remembers its orders.</summary>
    private readonly HashSet<int> _knownNumbers = [];

    /// <summary>What the clocks of the devices show when the clock of the run shows zero.</summary>
    public TimeSpan ClockStart { get; set; }

    /// <summary>The last report of each order.</summary>
    public OrderReport End { get; set; } = new(OrderState.Done);

    protected Checked<T> Connect<T>(
        DeviceEntry entry, PluginServices services, Func<FakeDevice, T> convert)
    {
        Entries.Add(entry);
        if (Problem is not null)
        {
            return new Checked<T>.NotValid(Problem);
        }

        Devices.Add(new FakeDevice(entry.Name, services.Clock)
        {
            ClockStart = ClockStart,
            KnownNumbers = _knownNumbers,
            End = End,
        });
        return new Checked<T>.Valid(convert(Devices[^1]));
    }
}

internal sealed class FakeArmPlugin(
    string name = "test-arm", string vendor = "Acme", string model = "Arm 1")
    : FakePlugin(name, vendor, model), IArmPlugin
{
    public Checked<IArm> Connect(DeviceEntry device, PluginServices services) =>
        Connect<IArm>(device, services, fake => fake);
}

internal sealed class FakeMachinePlugin(
    string name = "test-machine", string vendor = "Acme", string model = "Eye 1")
    : FakePlugin(name, vendor, model), IMachinePlugin
{
    public Checked<IMachine> Connect(DeviceEntry device, PluginServices services) =>
        Connect<IMachine>(device, services, fake => fake);
}

internal sealed class FakeStoragePlugin(
    string name = "test-storage", string vendor = "Acme", string model = "Rack 1")
    : FakePlugin(name, vendor, model), IStorageRobotPlugin
{
    public Checked<IStorageRobot> Connect(DeviceEntry device, PluginServices services) =>
        Connect<IStorageRobot>(device, services, fake => fake);
}

internal sealed class FakeFleetPlugin(
    string name = "test-fleet", string vendor = "Acme", string model = "Fleet 1")
    : FakePlugin(name, vendor, model), IFleetManagerPlugin
{
    public Checked<IFleetManager> Connect(DeviceEntry device, PluginServices services) =>
        Connect<IFleetManager>(device, services, fake => fake);
}
