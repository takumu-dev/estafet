using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Estafet.Scheduler.Plugins.Testing;
using Estafet.Scheduler.Plugins.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Estafet.Scheduler.Plugins.Stavrack.Tests;

/// <summary>The storage robot obeys the standard rules for all plugins.</summary>
public sealed class StavrackPluginTests : StorageRobotPluginRules<StavrackPlugin>
{
    [Fact]
    public async Task The_factory_file_sets_the_time_between_two_questions()
    {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await using TestDevice program = await StartDeviceAsync();
        program.Show(OrderState.Running);
        JumpingClock clock = new();
        await using IStorageRobot robot = Assert.IsType<Checked<IStorageRobot>.Valid>(
            Connect(program.Address, """{"ask_interval": 5}""", clock)).Value;

        Task<OrderReport> order = robot.StoreAsync(
            new StorageOrder(7, "B1", 2, 3), _ => { }, cancellation);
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
        Checked<IStorageRobot> result = Connect(
            "http://storage-robot-1:8080",
            $$"""{"ask_interval": {{seconds}}}""",
            new JumpingClock());

        Assert.Equal(
            "The setting ask_interval is not above 0.",
            Assert.IsType<Checked<IStorageRobot>.NotValid>(result).Reason);
    }

    protected override async Task<TestDevice> StartDeviceAsync()
    {
        TestRobot robot = new();
        await robot.StartAsync(HttpProtocols.Http1);
        return robot;
    }

    private static Checked<IStorageRobot> Connect(
        string address, string settings, JumpingClock clock)
    {
        using var json = JsonDocument.Parse(settings);
        StavrackPlugin plugin = new();
        return plugin.ConnectStorageRobot(
            new DeviceEntry("storage-robot-1", plugin.StorageRobots[0], address, json.RootElement),
            new PluginServices(clock, TimeProvider.System));
    }

    private sealed class TestRobot : WebTestDevice
    {
        protected override void AddServices(WebApplicationBuilder builder)
        {
            // The API needs no services.
        }

        protected override void MapApi(WebApplication server) =>
            _ = server.MapPost("/storage", async (HttpRequest request, CancellationToken cancelled) =>
            {
                using StreamReader reader = new(request.Body, Encoding.UTF8);
                string text = await reader.ReadToEndAsync(cancelled);
                Examples.Validate(text);
                XElement message =
                    XElement.Parse(text).Element(Examples.Soap + "Body")!.Elements().Single();
                // A server can select the operation with this header, and the standard has the marks.
                Assert.Equal(
                    $"\"{message.Name.NamespaceName}/{message.Name.LocalName}\"",
                    request.Headers["SOAPAction"]);
                Assert.Equal("text/xml; charset=utf-8", request.ContentType);
                int order = (int)message.Element(Examples.Storage + "order")!;
                return message.Name.LocalName == "GetOrder" ? GetOrder(order) : Start(order);
            });

        private static IResult Send(string example, int status = StatusCodes.Status200OK) =>
            Results.Text(Examples.Read(example), "text/xml", Encoding.UTF8, status);

        private IResult Start(int order)
        {
            AddOrder(order);
            return RefusesOrders ? Refuse() : Answer();
        }

        private IResult GetOrder(int order) => OrderNumbers.Contains(order) ? Answer() : Refuse();

        private static IResult Refuse() =>
            Send("refusal", StatusCodes.Status500InternalServerError);

        private IResult Answer() => Send(State switch
        {
            OrderState.Accepted => "store-accepted",
            OrderState.Running => "running",
            OrderState.Done => "done",
            _ => "failed",
        });
    }
}
