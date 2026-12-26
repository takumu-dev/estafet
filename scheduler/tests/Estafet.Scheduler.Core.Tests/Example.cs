using System.Text.Json;
using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

/// <summary>Runs that the tests use.</summary>
internal static class Example
{
    /// <summary>What a device has when the factory file gives no settings.</summary>
    public static JsonElement NoSettings { get; } = JsonDocument.Parse("{}").RootElement;

    public static string RunFilePath => Path.Combine(AppContext.BaseDirectory, "example.json");

    /// <summary>The first number is 1, and no file keeps the numbers.</summary>
    public static OrderNumbers OrderNumbers() => Assert.IsType<Checked<OrderNumbers>.Valid>(
        Execution.OrderNumbers.Open("", new FakeTimeProvider())).Value;

    /// <summary>One part, one arm, one inspection machine and some places.</summary>
    public static RunFile Run(int parts = 1, int places = 3, int stepsPerPart = 1) => new(
        Run: "run-7",
        Version: "0.1.0+abc",
        Seed: 42,
        FactoryFile: "name: standard\n",
        ScenarioFile: "name: one-part\n",
        Factory: "standard",
        Scenario: "one-part",
        PlannedArmMove: TimeSpan.FromSeconds(17),
        Arms:
        [
            new Arm(
                "arm-2", "inspection", "test-arm", "Acme", "Arm 1", "http://arm-2", NoSettings, ["B"]),
        ],
        Machines:
        [
            new Machine(
                "inspection-1",
                "inspection",
                "inspection",
                "test-machine",
                "Acme",
                "Eye 1",
                "http://inspection-1",
                NoSettings,
                ["B"]),
        ],
        Places:
        [
            .. Enumerable.Range(1, places).Select(
                number => new Place($"waiting-{number}", "inspection", PlaceType.Waiting)),
            new Place("inspection-1", "inspection", PlaceType.Machine),
        ],
        Programs:
        [
            new ProcessProgram("inspection", 1, TimeSpan.FromSeconds(20)),
            new ProcessProgram("inspection", 2, TimeSpan.FromSeconds(30)),
        ],
        Parts:
        [
            .. Enumerable.Range(1, parts).Select(number => new Part(
                $"B{number}",
                "B",
                $"waiting-{number}",
                [
                    .. Enumerable.Range(0, stepsPerPart).Select(
                        step => new RouteStep("inspection", 1 + (step % 2))),
                ],
                PlaceType.Waiting)),
        ]);
}
