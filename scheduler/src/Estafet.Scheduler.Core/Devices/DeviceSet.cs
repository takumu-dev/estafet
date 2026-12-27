using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Devices;

/// <summary>All devices of a run, by name.</summary>
internal sealed record DeviceSet(
    IReadOnlyDictionary<string, IArm> Arms,
    IReadOnlyDictionary<string, IMachine> Machines,
    IReadOnlyDictionary<string, IStorageRobot> StorageRobots,
    IReadOnlyDictionary<string, IFleetManager> FleetManagers) : IAsyncDisposable
{
    public IEnumerable<IDevice> All =>
        [.. Arms.Values, .. Machines.Values, .. StorageRobots.Values, .. FleetManagers.Values];

    public async ValueTask DisposeAsync()
    {
        foreach (IDevice device in All)
        {
            await device.DisposeAsync();
        }
    }
}
