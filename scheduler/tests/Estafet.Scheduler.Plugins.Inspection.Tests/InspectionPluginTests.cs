using System.Text.Json;
using System.Text.Json.Nodes;
using Estafet.Scheduler.Plugins.Testing;
using Estafet.Scheduler.Plugins.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Estafet.Scheduler.Plugins.Inspection.Tests;

/// <summary>The inspection machine obeys the standard rules for all plugins.</summary>
public sealed class InspectionPluginTests : MachinePluginRules<InspectionPlugin>
{
    [Fact]
    public async Task The_factory_file_sets_the_time_between_two_questions()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await using TestDevice program = await StartDeviceAsync();
        program.Show(OrderState.Running);
        JumpingClock clock = new();
        await using IMachine machine = Assert.IsType<Checked<IMachine>.Valid>(
            Connect(program.Address, """{"ask_interval": 5}""", clock)).Value;

        Task<OrderReport> order = machine.ProcessAsync(
            new ProcessOrder(7, "B1", 1), _ => { }, cancellation);
        while (clock.Now == TimeSpan.Zero)
        {
            await Task.Delay(1, cancellation);
        }

        program.Show(OrderState.Done);
        _ = await order;

        Assert.Equal(0, clock.Now.TotalSeconds % 5);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public void The_time_between_two_questions_must_be_above_0(string seconds)
    {
        Checked<IMachine> result = Connect(
            "http://inspection-1:8080",
            $$"""{"ask_interval": {{seconds}}}""",
            new JumpingClock());

        Assert.Equal(
            "The setting ask_interval is not above 0.",
            Assert.IsType<Checked<IMachine>.NotValid>(result).Reason);
    }

    protected override async Task<TestDevice> StartDeviceAsync()
    {
        TestMachine machine = new();
        await machine.StartAsync(HttpProtocols.Http1);
        return machine;
    }

    private static Checked<IMachine> Connect(string address, string settings, JumpingClock clock)
    {
        using var json = JsonDocument.Parse(settings);
        InspectionPlugin plugin = new();
        return plugin.Connect(
            new DeviceEntry("inspection-1", plugin.Products[0], address, json.RootElement),
            new PluginServices(clock, TimeProvider.System));
    }

    private sealed class TestMachine : WebTestDevice
    {
        protected override void AddServices(WebApplicationBuilder builder)
        {
            // The API needs no services.
        }

        protected override void MapApi(WebApplication server)
        {
            _ = server.MapPost("/inspections", (JsonObject body) =>
            {
                AddOrder((int?)body["order"] ?? 0);
                return RefusesOrders
                    ? Results.Json(new { reason = "busy", message = "Not now." }, statusCode: 409)
                    : Answer();
            });
            _ = server.MapGet("/inspections/{order}", (int order) => OrderNumbers.Contains(order)
                ? Answer()
                : Results.Json(
                    new { reason = "unknown_order", message = "No such order." }, statusCode: 404));
        }

        private IResult Answer() => State switch
        {
            OrderState.Accepted => Results.Json(new { state = "accepted", accepted_at = 5 }),
            OrderState.Running => Results.Json(new { state = "running", accepted_at = 5 }),
            OrderState.Done => Results.Json(
                new { state = "done", accepted_at = 5, ended_at = 25, result = "accepted" }),
            _ => Results.Json(new
            {
                state = "failed",
                accepted_at = 5,
                ended_at = 9,
                failure = "The inspection program stopped.",
            }),
        };
    }
}
