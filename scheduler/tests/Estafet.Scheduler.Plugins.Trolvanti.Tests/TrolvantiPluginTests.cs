using System.Text.Json.Nodes;
using Estafet.Scheduler.Plugins.Testing;
using Estafet.Scheduler.Plugins.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Estafet.Scheduler.Plugins.Trolvanti.Tests;

/// <summary>The fleet manager obeys the standard rules for all plugins.</summary>
public sealed class TrolvantiPluginTests : FleetManagerPluginRules<TrolvantiPlugin>
{
    protected override async Task<TestDevice> StartDeviceAsync()
    {
        TestFleetManager program = new();
        await program.StartAsync(HttpProtocols.Http1);
        return program;
    }

    /// <summary>Translates the states of the standard tests into those of the present step.</summary>
    private sealed class TestFleetManager : WebTestDevice
    {
        private static readonly string[] _bring = ["accepted", "to_start", "at_start"];
        private static readonly string[] _drive = ["loaded", "to_end", "at_end"];
        private static readonly string[] _release = ["unloaded", "unloaded", "completed"];
        private readonly HashSet<string> _done = [];
        private string[] _step = _bring;

        protected override void AddServices(WebApplicationBuilder builder)
        {
            // The API needs no services.
        }

        protected override void MapApi(WebApplication server)
        {
            _ = server.MapPost(
                "/transports",
                (JsonObject body) => Start((int?)body["order"] ?? 0, _bring, StatusCodes.Status201Created));
            _ = server.MapPost(
                "/transports/{order}/loaded",
                (int order) => Start(order, _drive, StatusCodes.Status202Accepted));
            _ = server.MapPost(
                "/transports/{order}/unloaded",
                (int order) => Start(order, _release, StatusCodes.Status202Accepted));
            _ = server.MapGet("/transports/{order}", (int order) => OrderNumbers.Contains(order)
                ? Results.Json(Transport())
                : Results.Json(
                    new { reason = "unknown_order", message = "No such order." }, statusCode: 404));
            _ = server.MapGet("/events", SendEventsAsync);
        }

        private IResult Start(int order, string[] step, int newStatus)
        {
            AddOrder(order);
            if (RefusesOrders)
            {
                return Results.Json(
                    new { reason = "wrong_state", message = "Not now." }, statusCode: 409);
            }

            bool isNew = _done.Add(step[0]);
            _step = step;
            if (isNew)
            {
                // The change comes as an event.
                Show(State);
            }

            return Results.Json(Transport(), statusCode: isNew ? newStatus : 200);
        }

        private async Task SendEventsAsync(HttpContext context)
        {
            context.Response.ContentType = "text/event-stream";
            Task changed = Changed;
            await context.Response.WriteAsync(": connected\n\n", context.RequestAborted);
            while (true)
            {
                await context.Response.Body.FlushAsync(context.RequestAborted);
                await changed.WaitAsync(context.RequestAborted);
                changed = Changed;
                if (_done.Count > 0)
                {
                    await context.Response.WriteAsync(
                        $"data: {Transport().ToJsonString()}\n\n", context.RequestAborted);
                }
            }
        }

        private JsonObject Transport()
        {
            JsonObject transport = new()
            {
                ["order"] = 7,
                ["part"] = "B1",
                ["start_area"] = "machining",
                ["end_area"] = "inspection",
                ["state"] = State is OrderState.Failed ? "failed" : _step[(int)State],
                ["accepted_at"] = 5,
                ["changed_at"] = 25,
                ["vehicle"] = "vehicle-1",
                ["dock"] = _step == _bring ? "machining-dock-1" : "inspection-dock-1",
            };
            if (State is OrderState.Running)
            {
                transport["expected_arrival"] = 62;
            }
            else if (State is OrderState.Failed)
            {
                transport["failure"] = "A wheel is lost.";
            }

            return transport;
        }
    }
}
