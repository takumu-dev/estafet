using System.Globalization;
using System.Text;
using Estafet.Scheduler.Plugins.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Xunit.Sdk;

namespace Estafet.Scheduler.Plugins.Tests.TwoApis;

/// <summary>One plugin supports two products with different APIs. Each class does the standard tests
/// with a device that has only the API of its product, so they fail if the plugin selects the wrong one.
/// </summary>
public sealed class TextMachineTests : MachinePluginRules<AcmePlugin>
{
    /// <summary>On a busy computer, a device can need some seconds until it answers again.</summary>
    [Fact]
    public async Task The_standard_tests_wait_for_a_slow_device()
    {
        await using SlowDeviceRules rules = new();
        await rules.InitializeAsync();

        await rules.The_device_is_ready_when_it_answers();
        await rules.An_order_continues_with_the_same_number_after_a_lost_connection();
    }

    /// <summary>The plugin makes a pause before its next try, so the time must pass.</summary>
    [Fact]
    public async Task The_standard_tests_start_an_order_when_the_first_try_fails()
    {
        await using LostRequestRules rules = new();
        await rules.InitializeAsync();

        await rules.An_order_reports_its_states_until_it_is_done();
    }

    /// <summary>The person who writes a plugin must see why no test starts.</summary>
    [Fact]
    public async Task The_standard_tests_show_why_the_plugin_refuses_the_test_device()
    {
        await using WrongAddressRules rules = new();

        FailException error =
            await Assert.ThrowsAsync<FailException>(async () => await rules.InitializeAsync());

        Assert.StartsWith(
            "The plugin refused the test device: The address \"http://",
            error.Message,
            StringComparison.Ordinal);
    }

    protected override DeviceProduct Product => AcmePlugin.TextMachine;

    protected override Task<TestDevice> StartDeviceAsync() =>
        Task.FromResult<TestDevice>(new TextDevice());

    private sealed class WrongAddressRules : MachinePluginRules<AcmePlugin>
    {
        protected override DeviceProduct Product => AcmePlugin.TextMachine;

        protected override Task<TestDevice> StartDeviceAsync() =>
            Task.FromResult<TestDevice>(new TextDevice(scheme: "http"));
    }

    private sealed class SlowDeviceRules : MachinePluginRules<AcmePlugin>
    {
        protected override DeviceProduct Product => AcmePlugin.TextMachine;

        protected override Task<TestDevice> StartDeviceAsync() =>
            Task.FromResult<TestDevice>(new TextDevice(startTime: TimeSpan.FromSeconds(3)));
    }

    private sealed class LostRequestRules : MachinePluginRules<AcmePlugin>
    {
        protected override DeviceProduct Product => AcmePlugin.TextMachine;

        protected override Task<TestDevice> StartDeviceAsync() =>
            Task.FromResult<TestDevice>(new TextDevice(losesFirstRequest: true));
    }

    private sealed class TextDevice : TestDevice
    {
        private readonly TextServer _server;
        private readonly TimeSpan _startTime;
        private readonly string _scheme;
        private volatile OrderState _state = OrderState.Accepted;
        private volatile bool _refusesOrders;

        public TextDevice(
            TimeSpan startTime = default, string scheme = "tcp", bool losesFirstRequest = false)
        {
            _scheme = scheme;
            _startTime = startTime;
            _server = new TextServer(
                () => _refusesOrders ? OrderState.Failed : _state, losesFirstRequest);
        }

        public override string Address =>
            string.Create(CultureInfo.InvariantCulture, $"{_scheme}://127.0.0.1:{_server.Port}");

        public override IReadOnlyList<int> OrderNumbers =>
        [
            .. from request in _server.Requests
               where request.StartsWith("START", StringComparison.Ordinal)
               select int.Parse(request.Split(' ')[1], CultureInfo.InvariantCulture),
        ];

        public override void Show(OrderState state) => _state = state;

        public override void RefuseOrders() => _refusesOrders = true;

        public override void Disconnect() => _server.Disconnect();

        public override void Reconnect() => _ = ReconnectAsync();

        public override void ReconnectWithoutAnswers() => _server.ReconnectWithoutAnswers();

        public override ValueTask DisposeAsync() => _server.DisposeAsync();

        private async Task ReconnectAsync()
        {
            if (_startTime > TimeSpan.Zero)
            {
                await Task.Delay(_startTime);
            }

            _server.Reconnect();
        }
    }

    private sealed class TextServer(Func<OrderState> state, bool losesFirstRequest)
        : TcpTestServer<string>
    {
        protected override async Task<string?> ReadAsync(
            Stream stream, CancellationToken cancellationToken)
        {
            StringBuilder line = new();
            byte[] next = new byte[1];
            while (await stream.ReadAsync(next, cancellationToken) == 1)
            {
                if (next[0] == '\n')
                {
                    return line.ToString();
                }

                _ = line.Append((char)next[0]);
            }

            return null;
        }

        protected override byte[]? Answer(string request) =>
            losesFirstRequest && Requests.Count == 1 ? null : [(byte)state().ToString()[0]];
    }
}

/// <summary>The same tests with the REST API.</summary>
public sealed class RestMachineTests : MachinePluginRules<AcmePlugin>
{
    protected override DeviceProduct Product => AcmePlugin.RestMachine;

    protected override async Task<TestDevice> StartDeviceAsync()
    {
        RestDevice device = new();
        await device.StartAsync(HttpProtocols.Http1);
        return device;
    }

    private sealed class RestDevice : WebTestDevice
    {
        protected override void MapApi(WebApplication server)
        {
            _ = server.MapPost("/orders/{order}", (int order) =>
            {
                AddOrder(order);
                return RefusesOrders
                    ? Results.Json(new { reason = "busy", message = "Not now." }, statusCode: 409)
                    : Answer();
            });
            _ = server.MapGet("/orders/{order}", (int order) =>
                OrderNumbers.Contains(order) ? Answer() : Results.NotFound());
        }

        private IResult Answer() => Results.Json(
            State is OrderState.Failed
                ? OrderReport.Failed("The lamp is broken.")
                : new OrderReport(State),
            JsonForm.Options);
    }
}
