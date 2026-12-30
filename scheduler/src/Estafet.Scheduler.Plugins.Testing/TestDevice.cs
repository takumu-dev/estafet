namespace Estafet.Scheduler.Plugins.Testing;

/// <summary>
/// A device program of a test, with the real API of the device. The standard tests tell it what to
/// do. It has a maximum of one order, and it does not start an order again that has the same number.
/// </summary>
public abstract class TestDevice : IAsyncDisposable
{
    /// <summary>The address in the form that people write in the factory file.</summary>
    public abstract string Address { get; }

    /// <summary>The order number of each request to do an order, also of a repeated one.</summary>
    public abstract IReadOnlyList<int> OrderNumbers { get; }

    /// <summary>From now on, the order of the device has this state. A failed one has a reason.
    /// </summary>
    /// <param name="state">The new state.</param>
    public abstract void Show(OrderState state);

    /// <summary>From now on, the device refuses each order and gives a reason.</summary>
    public abstract void RefuseOrders();

    /// <summary>Closes all connections. From now on, the device does not answer.</summary>
    public abstract void Disconnect();

    /// <summary>From now on, the device answers again.</summary>
    public abstract void Reconnect();

    /// <summary>From now on, the device accepts connections again, but it says nothing on them.
    /// </summary>
    public abstract void ReconnectWithoutAnswers();

    /// <summary>Stops the program of the device.</summary>
    public abstract ValueTask DisposeAsync();
}
