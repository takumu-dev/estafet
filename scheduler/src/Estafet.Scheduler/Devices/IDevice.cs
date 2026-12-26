namespace Estafet.Scheduler.Devices;

/// <summary>A device of the factory. The executor knows only these interfaces, and no device API.</summary>
internal interface IDevice
{
    string Name { get; }

    /// <summary>Waits until the program of the device answers.</summary>
    Task WaitUntilReadyAsync(CancellationToken cancellationToken);
}

/// <summary>A device that moves parts between places.</summary>
internal interface IArm : IDevice
{
    /// <summary>Does an order. Calls <paramref name="onReport"/> for each new state, and returns
    /// the last one.</summary>
    Task<OrderReport> MoveAsync(
        MoveOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken);
}

/// <summary>A device that processes a part in its place.</summary>
internal interface IMachine : IDevice
{
    /// <summary>Does an order. Calls <paramref name="onReport"/> for each new state, and returns
    /// the last one.</summary>
    Task<OrderReport> ProcessAsync(
        ProcessOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken);
}

/// <summary>All devices of a run, by name.</summary>
internal sealed record DeviceSet(
    IReadOnlyDictionary<string, IArm> Arms, IReadOnlyDictionary<string, IMachine> Machines)
{
    public IEnumerable<IDevice> All => [.. Arms.Values, .. Machines.Values];
}
