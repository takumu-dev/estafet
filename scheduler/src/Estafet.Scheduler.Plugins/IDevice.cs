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

/// <summary>
/// A robot that is attached to a rack, and moves parts between its cells and two transfer places. An
/// arm brings the parts to one transfer place, and takes them from the other one. The scheduler
/// selects the cell.
/// </summary>
public interface IStorageRobot : IDevice
{
    /// <summary>
    /// Moves a part from the transfer place for incoming parts into a cell, and waits for the end of
    /// the order. A lost connection does not end the order: the plugin connects again, and the device
    /// does an order with the same number only one time.
    /// </summary>
    /// <param name="order">The order.</param>
    /// <param name="onReport">Gets each new state of the order, also the last one.</param>
    /// <param name="cancellationToken">Ends the wait with an
    /// <see cref="OperationCanceledException"/>. The device can continue with the order.</param>
    /// <returns>The last state. It is done or failed.</returns>
    Task<OrderReport> StoreAsync(
        StorageOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken);

    /// <summary>
    /// Moves a part from a cell to the transfer place for outgoing parts, and waits for the end of the
    /// order. A lost connection has the same effect as in <see cref="StoreAsync"/>.
    /// </summary>
    /// <param name="order">The order.</param>
    /// <param name="onReport">Gets each new state of the order, also the last one.</param>
    /// <param name="cancellationToken">Ends the wait with an
    /// <see cref="OperationCanceledException"/>. The device can continue with the order.</param>
    /// <returns>The last state. It is done or failed.</returns>
    Task<OrderReport> RetrieveAsync(
        StorageOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken);
}

/// <summary>
/// A program that moves parts between areas with its vehicles. It selects the vehicle, the docks and
/// the way. The scheduler calls the three functions one after the other with the same order. When the
/// part of a transport is rejected before the loading, <see cref="DriveAsync"/> is not called. A lost
/// connection does not end a step: the plugin connects again, and the program does each step of an
/// order only one time. The program can do more than one transport at the same time.
/// </summary>
public interface IFleetManager : IDevice
{
    /// <summary>
    /// Brings an empty vehicle to a dock in the start area, and waits until it stands there. The last
    /// report has the name of the vehicle and the place of the dock. The vehicle stays there until
    /// <see cref="DriveAsync"/>, or until <see cref="ReleaseVehicleAsync"/> without a part.
    /// </summary>
    /// <param name="order">The order.</param>
    /// <param name="onReport">Gets each new state of this step, also the last one.</param>
    /// <param name="cancellationToken">Ends the wait with an
    /// <see cref="OperationCanceledException"/>. The program can continue with the step.</param>
    /// <returns>The last state. It is done or failed.</returns>
    Task<OrderReport> BringVehicleAsync(
        TransportOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken);

    /// <summary>
    /// Says that the part is on the vehicle and that the arm is not near it. Then waits until the
    /// vehicle stands at a dock in the end area. The last report has the name of the vehicle and the
    /// place of this dock. The vehicle stays there until <see cref="ReleaseVehicleAsync"/>.
    /// </summary>
    /// <param name="order">The order.</param>
    /// <param name="onReport">Gets each new state of this step, also the last one.</param>
    /// <param name="cancellationToken">Ends the wait with an
    /// <see cref="OperationCanceledException"/>. The program can continue with the step.</param>
    /// <returns>The last state. It is done or failed.</returns>
    Task<OrderReport> DriveAsync(
        TransportOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken);

    /// <summary>Says that the vehicle is empty and that the arm is not near it. The vehicle is then
    /// free for a different order.</summary>
    /// <param name="order">The order.</param>
    /// <param name="onReport">Gets each new state of this step, also the last one.</param>
    /// <param name="cancellationToken">Ends the wait with an
    /// <see cref="OperationCanceledException"/>. The program can continue with the step.</param>
    /// <returns>The last state. It is done or failed.</returns>
    Task<OrderReport> ReleaseVehicleAsync(
        TransportOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken);
}
