using System.Text.Json;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Plugins.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Acme.Estafet.Tests;

/// <summary>The base class has the standard tests for all plugins of machines. Add tests for the words
/// of your API to this class.</summary>
public sealed class AcmePluginTests : MachinePluginRules<AcmePlugin>
{
    /// <summary>The device has its own word for a part that is not good.</summary>
    [Fact]
    public async Task A_bad_part_is_a_complete_order_with_a_rejected_part()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await using TestEye eye = new() { FindsBadParts = true };
        await eye.StartAsync(HttpProtocols.Http1);
        eye.Show(OrderState.Done);
        await using IMachine machine = Connect(eye.Address);

        OrderReport last = await machine.ProcessAsync(
            new ProcessOrder(7, "B1", 1), _ => { }, cancellation);

        Assert.Equal(new OrderReport(OrderState.Done, Result: PartResult.Rejected), last);
    }

    /// <summary>Starts a small server that has the API of the device.</summary>
    protected override async Task<TestDevice> StartDeviceAsync()
    {
        TestEye eye = new();
        await eye.StartAsync(HttpProtocols.Http1);
        return eye;
    }

    private static IMachine Connect(string address)
    {
        using var settings = JsonDocument.Parse("{}");
        AcmePlugin plugin = new();
        return Assert.IsType<Checked<IMachine>.Valid>(plugin.ConnectMachine(
            new DeviceEntry("eye-1", plugin.Machines[0], address, settings.RootElement),
            new PluginServices(new JumpingClock(), TimeProvider.System))).Value;
    }

    /// <summary>The standard tests tell this device what to do, for example to refuse an order.</summary>
    private sealed class TestEye : WebTestDevice
    {
        public bool FindsBadParts { get; init; }

        protected override void MapApi(WebApplication server)
        {
            _ = server.MapPost("/inspections", (NewInspection inspection) =>
            {
                AddOrder(inspection.Number);
                return RefusesOrders
                    ? Results.Json(new { message = "The machine is busy." }, statusCode: 409)
                    : Answer();
            });
            _ = server.MapGet("/inspections/{number:int}", (int number) =>
                OrderNumbers.Contains(number)
                    ? Answer()
                    : Results.Json(new { message = "The inspection is unknown." }, statusCode: 404));
        }

        private IResult Answer() => State switch
        {
            OrderState.Done => Results.Json(new { state = FindsBadParts ? "bad" : "good" }),
            OrderState.Failed => Results.Json(new { state = "error", message = "The light is off." }),
            _ => Results.Json(new { state = "busy" }),
        };
    }

    private sealed record NewInspection(int Number, int Program);
}
