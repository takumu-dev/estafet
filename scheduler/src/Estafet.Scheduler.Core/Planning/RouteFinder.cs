using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Planning;

/// <summary>Finds the way of each part: the areas, the devices and the machines that can do its
/// processes. The launcher has the same rules for the areas.</summary>
internal static class RouteFinder
{
    /// <summary>Returns the ways, or the reason why a part has no way.</summary>
    /// <param name="run">The factory and the scenario.</param>
    /// <param name="parts">The parts that must be in the plan, in the sequence of the run.</param>
    public static Checked<PlanningProblem> Find(RunFile run, IReadOnlyList<Part> parts)
    {
        Places places = new(run, parts);
        List<PartRoute> routes = [];
        foreach (Part part in parts)
        {
            Way way = new(run, places, part);
            if (way.Find() is string problem)
            {
                return new Checked<PlanningProblem>.NotValid(problem);
            }

            routes.Add(way.ToRoute());
        }

        return new Checked<PlanningProblem>.Valid(new PlanningProblem(run, routes));
    }

    /// <summary>Counts the free places where parts can end. The parts go one after the other here, so
    /// there is always a plan in which each part finds its place empty.</summary>
    private sealed class Places(RunFile run, IReadOnlyList<Part> parts)
    {
        private readonly HashSet<string> _full = [.. parts.Select(part => part.Start)];

        public Place Named(string name) => run.Places.Single(place => place.Name == name);

        /// <summary>Selects the places where a part ends. The part stays in its area when this is
        /// possible.</summary>
        public PlaceGroup? TakeEnd(Part part, string area)
        {
            _ = _full.Remove(part.Start);
            Place? end = run.Places
                .Where(place => place.Type == part.EndType
                    && !_full.Contains(place.Name)
                    && CanEndAt(part, area, place))
                .OrderBy(place => place.Area != area)
                .FirstOrDefault();
            if (end is null)
            {
                return null;
            }

            _ = _full.Add(end.Name);
            return new PlaceGroup(
                end.Area, end.Type, end.Type is PlaceType.Storage ? RobotFor(part, end)?.Name : null);
        }

        /// <summary>Returns the storage robot that can move a part into a cell and out of it.</summary>
        public StorageRobot? RobotFor(Part part, Place cell) => run.StorageRobots.FirstOrDefault(
            robot => robot.AcceptedTypes.Contains(part.Type)
                && robot.Cells.Any(other => other.Place == cell.Name));

        public Arm? ArmFor(Part part, string area) => run.Arms.FirstOrDefault(
            arm => arm.Area == area && arm.AcceptedTypes.Contains(part.Type));

        public bool CanGoTo(Part part, string fromArea, string toArea) =>
            fromArea == toArea || (run.Fleet is not null && ArmFor(part, toArea) is not null);

        /// <summary>A transport can take a part to a cell or a bay place in a different area. A waiting
        /// place is only for the parts that are in its area.</summary>
        private bool CanEndAt(Part part, string area, Place place) => place.Type switch
        {
            PlaceType.Storage => RobotFor(part, place) is not null
                && CanGoTo(part, area, place.Area),
            PlaceType.Bay => CanGoTo(part, area, place.Area),
            _ => place.Area == area,
        };
    }

    /// <summary>The way of one part. It becomes longer until the part is at its end.</summary>
    private sealed class Way(RunFile run, Places places, Part part)
    {
        private readonly List<Stop> _stops = [];
        private readonly List<Movement> _movements = [];

        /// <summary>The area of the last stop.</summary>
        private string _area = "";

        /// <summary>The name of the last stop, for the reason of a problem.</summary>
        private string _place = part.Start;

        /// <summary>Follows the full route. Returns the reason when this is not possible.</summary>
        public string? Find()
        {
            Place start = places.Named(part.Start);
            _area = start.Area;
            _stops.Add(new StartStop(start));
            if (part.Steps.Count == 0 && start.Type == part.EndType)
            {
                return null;
            }

            return LeaveRack(start) ?? AddProcesses() ?? AddEnd();
        }

        public PartRoute ToRoute() => new(part, _stops, _movements, [.. Stays()], [.. Limits()]);

        /// <summary>An arm does not reach a cell, so a storage robot does the first movement.</summary>
        private string? LeaveRack(Place start)
        {
            if (start.Type is not PlaceType.Storage)
            {
                return null;
            }

            if (places.RobotFor(part, start) is not StorageRobot robot)
            {
                return $"No storage robot can take the part {part.Name} from the place {start.Name}.";
            }

            Add(robot, robot.PlannedMove, new TransferStop(robot.Outgoing));
            _place = robot.Outgoing;
            return null;
        }

        private string? AddProcesses()
        {
            foreach (RouteStep step in part.Steps)
            {
                ProcessProgram? program = run.Programs.FirstOrDefault(
                    program => program.MachineType == step.MachineType
                        && program.Number == step.Program);
                Machine[] machines = MachinesFor(step);
                if (machines.Length == 0 || program is null)
                {
                    return $"No machine can do the step {step.MachineType} {step.Program} "
                        + $"of the part {part.Name}.";
                }

                if (_stops[^1] is ProcessStop last && last.MachineType == step.MachineType)
                {
                    // The part stays in the machine for the next program.
                    _stops[^1] = StopFor(machines, [.. last.Programs, program]);
                }
                else if (GoTo(machines[0].Area, StopFor(machines, [program])) is string problem)
                {
                    return problem;
                }

                _place = machines[0].Name;
            }

            return null;
        }

        private static ProcessStop StopFor(
            IReadOnlyList<Machine> machines, IReadOnlyList<ProcessProgram> programs) => new(
                machines[0].Type,
                machines,
                programs,
                PlanTime.RoundUp(TimeOf(programs)));

        private static TimeSpan TimeOf(IReadOnlyList<ProcessProgram> programs) =>
            programs.Aggregate(TimeSpan.Zero, (sum, program) => sum + program.Duration);

        private string? AddEnd()
        {
            if (places.TakeEnd(part, _area) is not PlaceGroup end)
            {
                return $"There is no free place for the part {part.Name}.";
            }

            if (run.StorageRobots.FirstOrDefault(robot => robot.Name == end.Robot)
                is not StorageRobot robot)
            {
                return GoTo(end.Area, new EndStop(end));
            }

            if (GoTo(end.Area, new TransferStop(robot.Incoming)) is string problem)
            {
                return problem;
            }

            Add(robot, robot.PlannedMove, new EndStop(end));
            return null;
        }

        /// <summary>
        /// Returns the machines for a step. A part stays in its area when this is possible. If not, the
        /// first area with a machine and an arm for the part is the next one.
        /// </summary>
        private Machine[] MachinesFor(RouteStep step)
        {
            Machine[] possible =
            [
                .. run.Machines.Where(machine => machine.Type == step.MachineType
                    && machine.AcceptedTypes.Contains(part.Type)
                    && places.CanGoTo(part, _area, machine.Area)),
            ];
            string? area = possible.Any(machine => machine.Area == _area)
                ? _area
                : possible.FirstOrDefault()?.Area;
            return [.. possible.Where(machine => machine.Area == area)];
        }

        /// <summary>Adds the way to a stop, with a vehicle when the stop is in a different area.</summary>
        private string? GoTo(string area, Stop stop)
        {
            if (area != _area)
            {
                TimeSpan? trip = run.Fleet is Fleet { Vehicles.Count: > 0 } fleet
                    ? fleet.TripTime(_area, area)
                    : null;
                if (trip is not TimeSpan duration)
                {
                    return $"No vehicle can take the part {part.Name} from the area {_area} "
                        + $"to the area {area}.";
                }

                if (Move(new TripStop(_area, area, PlanTime.RoundUp(duration))) is string problem)
                {
                    return problem;
                }

                _area = area;
                _place = "vehicle";
            }

            return Move(stop);
        }

        /// <summary>Adds a movement of the arm in the area of the part.</summary>
        private string? Move(Stop to)
        {
            if (places.ArmFor(part, _area) is not Arm arm)
            {
                return $"No arm can take the part {part.Name} from the place {_place}.";
            }

            Add(arm, run.PlannedArmMove, to);
            return null;
        }

        private void Add(Device device, TimeSpan duration, Stop to)
        {
            bool canWait = device is Arm
                && _stops[^1] is not StartStop
                && to is not EndStop
                && run.Places.Any(
                    place => place.Type is PlaceType.Waiting && place.Area == _area);
            _movements.Add(new Movement(_area, device.Name, PlanTime.RoundUp(duration), canWait));
            _stops.Add(to);
        }

        /// <summary>Finds when the part needs a waiting place. It has one from the movement that takes it
        /// to a machine or a waiting place until it leaves the area.</summary>
        private IEnumerable<Stay> Stays()
        {
            for (int first = 0; first < _stops.Count; first++)
            {
                if (AreaWithPlaces(_stops[first]) is string area)
                {
                    int last = first;
                    while (last + 1 < _stops.Count && AreaWithPlaces(_stops[last + 1]) is not null)
                    {
                        last++;
                    }

                    yield return new Stay(
                        area,
                        first == 0 ? null : first - 1,
                        last == _movements.Count ? null : last);
                    first = last;
                }
                else if (first < _movements.Count
                    && _movements[first].CanWait
                    && AreaWithPlaces(_stops[first + 1]) is null)
                {
                    yield return new Stay(_movements[first].Area, first, first);
                }
            }
        }

        /// <summary>Returns the area of a stop at which the part keeps a waiting place.</summary>
        private string? AreaWithPlaces(Stop stop)
        {
            string? area = stop switch
            {
                StartStop { Place: { Type: PlaceType.Waiting } place } => place.Area,
                ProcessStop process => process.Machines[0].Area,
                EndStop { Places: { Type: PlaceType.Waiting } group } => group.Area,
                _ => null,
            };
            return run.Places.Any(place => place.Type is PlaceType.Waiting && place.Area == area)
                ? area
                : null;
        }

        private IEnumerable<RouteLimit> Limits()
        {
            int? before = null;
            bool isAfterLimit = false;
            for (int index = 0; index < _stops.Count; index++)
            {
                if (_stops[index] is not ProcessStop process)
                {
                    continue;
                }

                TimeLimit? found = null;
                if (before is int from)
                {
                    var last = (ProcessStop)_stops[from];
                    found = run.TimeLimits.FirstOrDefault(
                        limit => limit.After == last.MachineType && limit.Before == process.MachineType);
                    if (found is not null)
                    {
                        yield return new RouteLimit(
                            from,
                            index,
                            found,
                            CanStartLater: !isAfterLimit || last.Programs.Count > 1,
                            PlanTime.RoundDown(TimeOf(last.Programs)));
                    }
                }

                (before, isAfterLimit) = (index, found is not null);
            }
        }
    }
}
