using Estafet.Scheduler.Plugins;
using Microsoft.Data.Sqlite;

namespace Estafet.Scheduler.TestPlugin;

/// <summary>The plugin of an invented vendor. Its machine needs no connection.</summary>
public sealed class AcmePlugin : IMachinePlugin
{
    public string Name => "acme";

    public IReadOnlyList<DeviceProduct> Machines { get; } = [new("Acme", "Eye 1")];

    public Checked<IMachine> ConnectMachine(DeviceEntry device, PluginServices services) =>
#pragma warning disable CA2000 // The scheduler gets the machine, and disposes it.
        new Checked<IMachine>.Valid(new Machine(device.Name));
#pragma warning restore CA2000
}

/// <summary>A machine that keeps its orders in a database in the memory. This uses the library in
/// machine code from the folder of the plugin.</summary>
internal sealed class Machine : IMachine
{
    private readonly SqliteConnection _orders = new("Data Source=:memory:");

    public Machine(string name)
    {
        Name = name;
        _orders.Open();
        _ = Execute("CREATE TABLE device_order (number INTEGER PRIMARY KEY)");
    }

    public string Name { get; }

    public ValueTask DisposeAsync() => _orders.DisposeAsync();

    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<OrderReport> ProcessAsync(
        ProcessOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken)
    {
        _ = Execute("INSERT INTO device_order VALUES ($number)", order.Number);
        OrderReport report = new(OrderState.Done);
        onReport(report);
        return Task.FromResult(report);
    }

    private int Execute(string text, int number = 0)
    {
        using SqliteCommand command = _orders.CreateCommand();
#pragma warning disable CA2100 // The text comes only from this class.
        command.CommandText = text;
#pragma warning restore CA2100
        _ = command.Parameters.AddWithValue("$number", number);
        return command.ExecuteNonQuery();
    }
}
