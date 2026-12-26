namespace Estafet.Scheduler.Plugins;

/// <summary>
/// A device of the factory. The scheduler knows only these interfaces, and no device API. The
/// disposal closes the connection. The device itself continues.
/// </summary>
public interface IDevice : IAsyncDisposable
{
    /// <summary>The name of the device in the factory file.</summary>
    string Name { get; }

    /// <summary>Waits without a limit until the device answers.</summary>
    /// <param name="cancellationToken">Ends the wait.</param>
    Task WaitUntilReadyAsync(CancellationToken cancellationToken);
}

/// <summary>A device that moves parts between places.</summary>
public interface IArm : IDevice
{
    /// <summary>
    /// Does an order, and waits for its end. A lost connection does not end the order: the plugin
    /// connects again, and the device does an order with the same number only one time.
    /// </summary>
    /// <param name="order">The order.</param>
    /// <param name="onReport">Gets each new state of the order, also the last one.</param>
    /// <param name="cancellationToken">Ends the wait with an
    /// <see cref="OperationCanceledException"/>. The device can continue with the order.</param>
    /// <returns>The last state. It is done or failed.</returns>
    Task<OrderReport> MoveAsync(
        MoveOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken);
}

/// <summary>A device that processes a part in its place.</summary>
public interface IMachine : IDevice
{
    /// <summary>
    /// Does an order, and waits for its end. A lost connection does not end the order: the plugin
    /// connects again, and the device does an order with the same number only one time.
    /// </summary>
    /// <param name="order">The order.</param>
    /// <param name="onReport">Gets each new state of the order, also the last one.</param>
    /// <param name="cancellationToken">Ends the wait with an
    /// <see cref="OperationCanceledException"/>. The device can continue with the order.</param>
    /// <returns>The last state. It is done or failed.</returns>
    Task<OrderReport> ProcessAsync(
        ProcessOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken);
}
