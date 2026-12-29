using System.Globalization;
using System.Text.Json;
using Estafet.Scheduler.Plugins.Testing;

namespace Estafet.Scheduler.Plugins.Grumholt.Tests;

/// <summary>The arm with text commands obeys the standard rules for all plugins.</summary>
public sealed class GrumholtPluginTests : ArmPluginRules<GrumholtPlugin>
{
    [Fact]
    public async Task The_factory_file_sets_the_time_between_two_questions()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await using TestDevice program = await StartDeviceAsync();
        program.Show(OrderState.Running);
        JumpingClock clock = new();
        await using IArm arm = Assert.IsType<Checked<IArm>.Valid>(
            Connect(program.Address, """{"ask_interval": 3600}""", clock)).Value;

        Task<OrderReport> order = arm.MoveAsync(
            new MoveOrder(7, "B1", "waiting-1", "machine-1"), _ => { }, cancellation);
        while (clock.Now == TimeSpan.Zero)
        {
            await Task.Delay(1, cancellation);
        }

        program.Show(OrderState.Done);
        _ = await order;

        // With the standard time of 1 second, the clock does not come to a full hour in this test.
        Assert.Equal(0, clock.Now.TotalSeconds % 3600);
    }

    [Theory]
    [InlineData("tcp://arm-3:4001", """{"ask_interval": 0}""", "The setting ask_interval is not above 0.")]
    [InlineData("tcp://arm-3:4001", """{"ask_interval": -1}""", "The setting ask_interval is not above 0.")]
    [InlineData(
        "http://arm-3:4001",
        "{}",
        "The address \"http://arm-3:4001\" does not have the form tcp://host:port.")]
    public void An_incorrect_entry_is_refused_with_the_reason(
        string address, string settings, string reason) =>
        Assert.Equal(
            reason,
            Assert.IsType<Checked<IArm>.NotValid>(
                Connect(address, settings, new JumpingClock())).Reason);

    protected override Task<TestDevice> StartDeviceAsync() =>
        Task.FromResult<TestDevice>(new TestArm());

    private static Checked<IArm> Connect(string address, string settings, JumpingClock clock)
    {
        using var json = JsonDocument.Parse(settings);
        GrumholtPlugin plugin = new();
        return plugin.ConnectArm(
            new DeviceEntry("arm-3", plugin.Arms[0], address, json.RootElement),
            new PluginServices(clock, TimeProvider.System));
    }

    private sealed class TestArm : TestDevice
    {
        private readonly LineServer _server;
        private volatile OrderState _state = OrderState.Accepted;
        private volatile bool _refusesOrders;

        public TestArm() => _server = new LineServer(request => Answer(request) + "\r\n");

        public override string Address =>
            string.Create(CultureInfo.InvariantCulture, $"tcp://127.0.0.1:{_server.Port}");

        public override IReadOnlyList<int> OrderNumbers =>
        [
            .. from request in _server.Requests
               where request.StartsWith("MOVE", StringComparison.Ordinal)
               select int.Parse(request.Split(' ')[1], CultureInfo.InvariantCulture),
        ];

        public override void Show(OrderState state) => _state = state;

        public override void RefuseOrders() => _refusesOrders = true;

        public override void Disconnect() => _server.Disconnect();

        public override void Reconnect() => _server.Reconnect();

        public override void ReconnectWithoutAnswers() => _server.ReconnectWithoutAnswers();

        public override ValueTask DisposeAsync() => _server.DisposeAsync();

        private string Answer(string request) => request switch
        {
            _ when request == Examples.Read("move") =>
                Examples.Read(_refusesOrders ? "refusal" : "accepted"),
            _ when request == Examples.Read("state") => Examples.Read(_state switch
            {
                OrderState.Accepted or OrderState.Running => "running",
                OrderState.Done => "done",
                _ => "failed",
            }),
            _ => "ERROR 10 UNKNOWN ORDER",
        };
    }
}
