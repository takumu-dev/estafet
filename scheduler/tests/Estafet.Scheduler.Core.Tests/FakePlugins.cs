using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Tests;

/// <summary>What the two plugins of the tests have in common.</summary>
internal abstract class FakePlugin(string name, string model) : IDevicePlugin
{
    public string Name => name;

    public IReadOnlyList<DeviceProduct> Products { get; } =
        [new("Acme", model), new("Acme", model + " Pro")];

    /// <summary>What the scheduler said about each device.</summary>
    public List<DeviceEntry> Entries { get; } = [];

    /// <summary>The devices that the plugin made.</summary>
    public List<FakeDevice> Devices { get; } = [];

    /// <summary>When this is not null, the plugin accepts no device.</summary>
    public string? Problem { get; set; }

    protected Checked<T> Connect<T>(
        DeviceEntry entry, PluginServices services, Func<FakeDevice, T> convert)
    {
        Entries.Add(entry);
        if (Problem is not null)
        {
            return new Checked<T>.NotValid(Problem);
        }

        Devices.Add(new FakeDevice(entry.Name, services.Clock));
        return new Checked<T>.Valid(convert(Devices[^1]));
    }
}

internal sealed class FakeArmPlugin() : FakePlugin("test-arm", "Arm 1"), IArmPlugin
{
    public Checked<IArm> Connect(DeviceEntry device, PluginServices services) =>
        Connect<IArm>(device, services, fake => fake);
}

internal sealed class FakeMachinePlugin(string name = "test-machine", string model = "Eye 1")
    : FakePlugin(name, model), IMachinePlugin
{
    public Checked<IMachine> Connect(DeviceEntry device, PluginServices services) =>
        Connect<IMachine>(device, services, fake => fake);
}
