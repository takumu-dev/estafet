using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

/// <summary>Runs that the tests use.</summary>
internal static class Example
{
    public static string RunFilePath => Path.Combine(AppContext.BaseDirectory, "example.json");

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
        Arms: [new Arm("arm-2", "inspection", ArmApi.Grpc)],
        Machines: [new Machine("inspection-1", "inspection", MachineType.Inspection)],
        Places:
        [
            .. Enumerable.Range(1, places).Select(
                number => new Place($"waiting-{number}", "inspection", PlaceType.Waiting)),
            new Place("inspection-1", "inspection", PlaceType.Machine),
        ],
        Programs:
        [
            new ProcessProgram(MachineType.Inspection, 1, TimeSpan.FromSeconds(20)),
            new ProcessProgram(MachineType.Inspection, 2, TimeSpan.FromSeconds(30)),
        ],
        Parts:
        [
            .. Enumerable.Range(1, parts).Select(number => new Part(
                $"B{number}",
                "B",
                $"waiting-{number}",
                [
                    .. Enumerable.Range(0, stepsPerPart).Select(
                        step => new RouteStep(MachineType.Inspection, 1 + (step % 2))),
                ],
                PlaceType.Waiting)),
        ]);
}
