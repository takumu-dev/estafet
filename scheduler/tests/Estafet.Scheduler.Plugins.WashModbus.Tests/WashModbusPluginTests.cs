using System.Globalization;
using System.Text.Json;
using Estafet.Scheduler.Plugins.Testing;

namespace Estafet.Scheduler.Plugins.WashModbus.Tests;

/// <summary>The wash with Modbus TCP obeys the standard rules for all plugins.</summary>
public sealed class WashModbusPluginTests : MachinePluginRules<WashModbusPlugin>
{
    [Theory]
    [InlineData("tcp://wash-1:502", """{"ask_interval": 0}""", "The setting ask_interval is not above 0.")]
    [InlineData("tcp://wash-1:502", """{"ask_interval": -1}""", "The setting ask_interval is not above 0.")]
    [InlineData(
        "http://wash-1:502", "{}", "The address \"http://wash-1:502\" does not have the form tcp://host:port.")]
    public void An_incorrect_entry_is_refused_with_the_reason(
        string address, string settings, string reason)
    {
        using var json = JsonDocument.Parse(settings);
        WashModbusPlugin plugin = new();

        Checked<IMachine> result = plugin.Connect(
            new DeviceEntry("wash-1", plugin.Products[0], address, json.RootElement),
            new PluginServices(new JumpingClock(), TimeProvider.System));

        Assert.Equal(reason, Assert.IsType<Checked<IMachine>.NotValid>(result).Reason);
    }

    protected override Task<TestDevice> StartDeviceAsync() =>
        Task.FromResult<TestDevice>(new TestWash());

    /// <summary>A wash that shows the state of the test for the order of its last start.</summary>
    private sealed class TestWash : TestDevice
    {
        private const string _write = "10";
        private readonly ModbusServer _server;
        private volatile OrderState _state = OrderState.Accepted;
        private volatile bool _refusesOrders;

        public TestWash() => _server = new ModbusServer(Answer);

        public override string Address =>
            string.Create(CultureInfo.InvariantCulture, $"tcp://127.0.0.1:{_server.Port}");

        public override IReadOnlyList<int> OrderNumbers =>
        [
            .. from request in _server.Requests
               let bytes = request.Split(' ')
               where bytes[7] == _write
               select int.Parse(
                   string.Concat(bytes[13..17]), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
        ];

        public override void Show(OrderState state) => _state = state;

        public override void RefuseOrders() => _refusesOrders = true;

        public override void Disconnect() => _server.Disconnect();

        public override void Reconnect() => _server.Reconnect();

        public override void ReconnectWithoutAnswers() => _server.ReconnectWithoutAnswers();

        public override ValueTask DisposeAsync() => _server.DisposeAsync();

        private string Answer(string request)
        {
            string[] bytes = request.Split(' ');
            int message = int.Parse(
                string.Concat(bytes[..2]), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (bytes[7] == _write)
            {
                return Examples.Read("started", message);
            }

            if (OrderNumbers.Count == 0)
            {
                return Examples.Read("ready", message);
            }

            string answer = Examples.Read(
                _refusesOrders ? "refused-no-part" : _state switch
                {
                    OrderState.Accepted or OrderState.Running => "running",
                    OrderState.Done => "done",
                    _ => "failed",
                },
                message);
            string number = Convert.ToHexString(
                [0, 0, (byte)(OrderNumbers[^1] >> 8), (byte)OrderNumbers[^1]]);
            return answer.Replace("00 01 11 71", number, StringComparison.Ordinal);
        }
    }
}
