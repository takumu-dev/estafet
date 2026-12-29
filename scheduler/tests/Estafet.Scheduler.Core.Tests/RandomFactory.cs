using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

/// <summary>Makes factories with random areas, devices, places, times and parts. Not each part can
/// always reach its end.</summary>
internal sealed class RandomFactory(int seed)
{
    private static readonly string[] _machineTypes = ["heat", "paint", "measure"];
    private static readonly string[] _partTypes = ["X", "Y", "Z"];

    /// <summary>Not cryptography: the same seed must give the same factories.</summary>
    private readonly Random _random = new(seed);

    /// <summary>Returns the next factory.</summary>
    /// <param name="maxParts">The largest number of parts.</param>
    public RunFile Next(int maxParts)
    {
        RunFile example = Example.Run();
        string[] areas = [.. Enumerable.Range(1, _random.Next(1, 4)).Select(number => $"area-{number}")];
        Machine[] machines = [.. Machines(example.Machines[0], areas)];
        StorageRobot[] robots = [.. areas.Where(_ => IsTrue(0.4)).Select(StorageRobot)];
        Place[] places =
        [
            .. areas.SelectMany(area => Places(area, "waiting", PlaceType.Waiting, _random.Next(1, 6))),
            .. areas.SelectMany(area => Places(area, "dock", PlaceType.Dock, 2)),
            .. Places(areas[^1], "bay", PlaceType.Bay, _random.Next(0, 6)),
            .. machines.Select(machine => Example.Place(machine.Name, machine.Area, PlaceType.Machine)),
            .. robots.SelectMany(PlacesOf),
            .. Places(areas[0], "reject", PlaceType.Reject, 6),
        ];
        return example with
        {
            PlannedArmMove = Time(5, 20),
            // The random delays of these tests are at most 5 times the longest program.
            LongestDelay = TimeSpan.FromSeconds(1000),
            Arms =
            [
                .. areas.Select(area => example.Arms[0] with
                {
                    Name = $"arm-{area}", Area = area, AcceptedTypes = _partTypes,
                }),
            ],
            Machines = machines,
            StorageRobots = robots,
            Places = places,
            Programs =
            [
                .. from type in _machineTypes
                   from number in Enumerable.Range(1, 2)
                   select new ProcessProgram(type, number, Time(10, 200)),
            ],
            TimeLimits = [.. TimeLimits()],
            Parts = [.. Parts(places, _random.Next(1, maxParts + 1))],
            Fleet = new Fleet(
                new FleetManager(
                    "fleet", "test-fleet", "Acme", "Fleet 1", "http://fleet", Example.NoSettings),
                [
                    .. Enumerable.Range(1, _random.Next(1, 4)).Select(number => new Vehicle(
                        $"vehicle-{number}", "Acme", "Car 1", $"{Any(areas)}-dock-1")),
                ],
                [
                    .. from start in areas
                       from end in areas
                       where start != end
                       select new PlannedTransport(start, end, Time(10, 60)),
                ]),
        };
    }

    /// <summary>Each type of machine has one machine for all parts, and sometimes a second one that
    /// accepts only one type of part.</summary>
    private IEnumerable<Machine> Machines(Machine example, string[] areas)
    {
        foreach (string type in _machineTypes)
        {
            string area = Any(areas);
            Machine first = example with
            {
                Name = $"{type}-1",
                Type = type,
                Area = area,
                AcceptedTypes = _partTypes,
            };
            yield return first;
            if (IsTrue(0.5))
            {
                yield return first with
                {
                    Name = $"{type}-2",
                    Area = IsTrue(0.7) ? area : Any(areas),
                    AcceptedTypes = [Any(_partTypes)],
                };
            }
        }
    }

    private StorageRobot StorageRobot(string area) => new(
        $"robot-{area}", area, "test-storage", "Acme", "Rack 1", $"http://{area}", Example.NoSettings,
        _partTypes, $"{area}-in", $"{area}-out",
        [.. Enumerable.Range(1, 6).Select(column => new Cell($"{area}-cell-{column}", 1, column))],
        Time(5, 20));

    private static IEnumerable<Place> PlacesOf(StorageRobot robot) =>
    [
        Example.Place(robot.Incoming, robot.Area, PlaceType.Transfer),
        Example.Place(robot.Outgoing, robot.Area, PlaceType.Transfer),
        .. robot.Cells.Select(cell => Example.Place(cell.Place, robot.Area, PlaceType.Storage)),
    ];

    private static IEnumerable<Place> Places(string area, string name, PlaceType type, int count) =>
        Enumerable.Range(1, count).Select(number => Example.Place($"{area}-{name}-{number}", area, type));

    private IEnumerable<TimeLimit> TimeLimits()
    {
        foreach ((string after, string before) in new[] { ("heat", "paint"), ("paint", "measure") })
        {
            if (IsTrue(0.5))
            {
                TimeSpan planned = Time(5, 200);
                yield return new TimeLimit(after, before, planned, planned + Time(0, 100));
            }
        }
    }

    private IEnumerable<Part> Parts(Place[] places, int count)
    {
        Place[] starts =
        [
            .. places.Where(place => place.Type is PlaceType.Waiting or PlaceType.Bay or PlaceType.Storage),
        ];
        _random.Shuffle(starts);
        PlaceType[] ends = [.. starts.Select(place => place.Type).Distinct()];
        return starts.Take(count).Select((start, index) => new Part(
            $"P{index + 1}",
            Any(_partTypes),
            start.Name,
            [
                .. Enumerable.Range(0, _random.Next(0, 5)).Select(
                    _ => new RouteStep(Any(_machineTypes), _random.Next(1, 3))),
            ],
            Any(ends)));
    }

    /// <summary>The planner uses tenths of a second, so many of these times do not fit.</summary>
    private TimeSpan Time(int min, int max) =>
        TimeSpan.FromMilliseconds(_random.Next(min * 1000, max * 1000));

    private bool IsTrue(double chance) => _random.NextDouble() < chance;

    private T Any<T>(T[] values) => values[_random.Next(values.Length)];
}
