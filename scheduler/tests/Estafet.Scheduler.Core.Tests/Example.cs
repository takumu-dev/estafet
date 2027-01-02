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

    public static string RunFileWithVehiclesPath =>
        Path.Combine(AppContext.BaseDirectory, "example-with-vehicles.json");

    public static string RunFileWithStoragePath =>
        Path.Combine(AppContext.BaseDirectory, "example-with-storage.json");

    /// <summary>A factory with invented types of machines. No code of the scheduler has their names.
    /// </summary>
    public static string RunFileWithInventedMachinesPath =>
        Path.Combine(AppContext.BaseDirectory, "heat-and-measure.json");

    /// <summary>The factory small with 12 parts of three types.</summary>
    public static string RunFileWithTwelvePartsPath =>
        Path.Combine(AppContext.BaseDirectory, "twelve-parts.json");

    /// <summary>The first number is 1, and no file keeps the numbers.</summary>
    public static OrderNumbers OrderNumbers() => Assert.IsType<Checked<OrderNumbers>.Valid>(
        Execution.OrderNumbers.Open("", new FakeTimeProvider())).Value;

    /// <summary>No step comes to its maximum time, because this time stands still.</summary>
    public static StepLimits NoStepLimits() =>
        new(TimeSpan.FromDays(1), new TestClock(), new FakeTimeProvider());

    /// <summary>One part, one arm, one inspection machine and some places.</summary>
    public static RunFile Run(int parts = 1, int places = 3, int stepsPerPart = 1) => new(
        Run: "run-7",
        Version: "0.1.0+abc",
        Seed: 42,
        FactoryFile: "name: small\n",
        ProductsFile: "name: short-steps\n",
        ScenarioFile: "name: one-part\n",
        Factory: "small",
        Scenario: "one-part",
        PlannedArmMove: TimeSpan.FromSeconds(17),
        LongestDelay: TimeSpan.FromSeconds(600),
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
        StorageRobots: [],
        Places:
        [
            .. Enumerable.Range(1, places).Select(
                number => Place($"waiting-{number}", "inspection", PlaceType.Waiting)),
            Place("inspection-1", "inspection", PlaceType.Machine),
        ],
        Programs:
        [
            new ProcessProgram("inspection", 1, TimeSpan.FromSeconds(20)),
            new ProcessProgram("inspection", 2, TimeSpan.FromSeconds(30)),
        ],
        TimeLimits: [],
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

    /// <summary>The same run, but some of its parts are spare parts.</summary>
    public static RunFile WithSpareParts(RunFile run, params string[] names) => run with
    {
        Parts = [.. run.Parts.Select(part => part with { IsSpare = names.Contains(part.Name) })],
    };

    /// <summary>A place whose position has no effect.</summary>
    public static Place Place(string name, string area, PlaceType type) =>
        new(name, area, type, 0, 0, 0);

    /// <summary>The example with a rack that has cells in each area with a storage robot. All parts
    /// start in the lowest cells of the first area, and end in a cell.</summary>
    public static RunFile RunWithStorage(RunFile run, int rows, int columns, params string[] areas) =>
        run with
        {
            StorageRobots = [.. areas.Select(area => new StorageRobot(
                $"robot-{area}", area, "test-storage", "Acme", "Rack 1", $"http://{area}", NoSettings,
                ["B"], $"{area}-in", $"{area}-out", Cells(area, rows, columns),
                TimeSpan.FromSeconds(12)))],
            Places =
            [
                .. run.Places,
                .. areas.SelectMany(area => (Place[])
                [
                    new Place($"{area}-in", area, PlaceType.Transfer, 0, 1, 0.4),
                    new Place($"{area}-out", area, PlaceType.Transfer, 0, 3, 0.4),
                    .. Cells(area, rows, columns).Select(cell => new Place(
                        cell.Place, area, PlaceType.Storage, 1, cell.Column, 0.4 * cell.Row)),
                ]),
            ],
            Parts =
            [
                .. run.Parts.Select((part, index) => part with
                {
                    Start = Cells(areas[0], rows, columns)[index].Place,
                    EndType = PlaceType.Storage,
                }),
            ],
        };

    private static Cell[] Cells(string area, int rows, int columns) =>
    [
        .. from row in Enumerable.Range(1, rows)
           from column in Enumerable.Range(1, columns)
           select new Cell($"{area}-{row}-{column}", row, column),
    ];

    /// <summary>Two areas with two vehicles. Each part goes to the CNC, and then to the inspection
    /// machine in the other area.</summary>
    public static RunFile RunInTwoAreas(int parts = 1, int vehicles = 2)
    {
        RunFile run = Run(parts, places: parts);
        return run with
        {
            Arms =
            [
                run.Arms[0],
                run.Arms[0] with { Name = "arm-1", Area = "machining", Address = "http://arm-1" },
            ],
            Machines =
            [
                run.Machines[0],
                run.Machines[0] with
                {
                    Name = "cnc-1", Area = "machining", Type = "cnc", Address = "http://cnc-1",
                },
            ],
            Places =
            [
                .. run.Places,
                Place("inspection-dock-1", "inspection", PlaceType.Dock),
                Place("inspection-dock-2", "inspection", PlaceType.Dock),
                .. Enumerable.Range(1, parts).Select(
                    number => Place($"rack-{number}", "machining", PlaceType.Waiting)),
                Place("cnc-1", "machining", PlaceType.Machine),
                Place("machining-dock-1", "machining", PlaceType.Dock),
                Place("machining-dock-2", "machining", PlaceType.Dock),
            ],
            Programs = [.. run.Programs, new ProcessProgram("cnc", 1, TimeSpan.FromSeconds(30))],
            Parts =
            [
                .. run.Parts.Select((part, index) => part with
                {
                    Start = $"rack-{index + 1}",
                    Steps = [new RouteStep("cnc", 1), .. part.Steps],
                }),
            ],
            Fleet = new Fleet(
                new FleetManager(
                    "fleet-1", "test-fleet", "Acme", "Fleet 1", "http://fleet-1", NoSettings),
                [
                    .. new[]
                    {
                        new Vehicle("vehicle-1", "Acme", "Car 1", "machining-dock-1"),
                        new Vehicle("vehicle-2", "Acme", "Car 1", "inspection-dock-2"),
                    }.Take(vehicles),
                ],
                [
                    new PlannedTransport("machining", "inspection", TimeSpan.FromSeconds(20)),
                    new PlannedTransport("inspection", "machining", TimeSpan.FromSeconds(25)),
                ]),
        };
    }
}
