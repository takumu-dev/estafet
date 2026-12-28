using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Planning;

/// <summary>Finds the way of each part: the areas, the devices and the machines that can do its
/// processes. The launcher has the same rules for the areas.</summary>
internal static class RouteFinder
{
    /// <summary>Returns the remaining ways, or the reason why a part has no way.</summary>
    /// <param name="run">The factory and the scenario.</param>
    /// <param name="state">Where all parts and vehicles are.</param>
    /// <param name="ends">The names of the places where parts end in an earlier plan. A part keeps its
    /// place when this is possible.</param>
    public static Checked<PlanningProblem> Find(
        RunFile run, FactoryState state, IReadOnlyDictionary<string, string>? ends = null)
    {
        state = state.InPlanTime();
        Places places = new(run, state, ends ?? new Dictionary<string, string>());
        List<PartRoute> routes = [];
        foreach (PartState part in state.Parts)
        {
            Way way = new(run, places, part, state.VehicleFor(part.Part.Name));
            if (way.Find() is string problem)
            {
                return new Checked<PlanningProblem>.NotValid(problem);
            }

            routes.Add(way.ToRoute());
        }

        return new Checked<PlanningProblem>.Valid(new PlanningProblem(run, state, routes));
    }

    /// <summary>Counts the free places where parts can end. The parts go one after the other here, so
    /// there is always a plan in which each part finds its place empty.</summary>
    private sealed class Places(
        RunFile run, FactoryState state, IReadOnlyDictionary<string, string> ends)
    {
        private readonly HashSet<string> _full =
            [.. state.Parts.Select(part => part.Place).OfType<string>(), .. ends.Values];

        public Place Named(string name) => run.Places.Single(place => place.Name == name);

        /// <summary>Selects the places where a part ends. The part stays in its area when this is
        /// possible.</summary>
        public PlaceGroup? TakeEnd(PartState state, string area)
        {
            Part part = state.Part;
            string? planned = ends.GetValueOrDefault(part.Name);
            _ = _full.Remove(state.Place ?? "");
            _ = _full.Remove(planned ?? "");
            Place? end = run.Places
                .Where(place => place.Type == state.EndType
                    && !_full.Contains(place.Name)
                    && CanEndAt(part, area, place))
                .OrderBy(place => place.Name != planned)
                .ThenBy(place => place.Area != area)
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

        /// <summary>A transport can take a part to a cell, a bay place or a reject place in a different
        /// area. A waiting place is only for the parts that are in its area.</summary>
        private bool CanEndAt(Part part, string area, Place place) => place.Type switch
        {
            PlaceType.Storage => RobotFor(part, place) is not null
                && CanGoTo(part, area, place.Area),
            PlaceType.Bay or PlaceType.Reject => CanGoTo(part, area, place.Area),
            _ => place.Area == area,
        };
    }

    /// <summary>The way of one part. It becomes longer until the part is at its end.</summary>
    private sealed class Way(RunFile run, Places places, PartState state, VehicleState? vehicle)
    {
        private readonly Part _part = state.Part;
        private readonly List<Stop> _stops = [];
        private readonly List<Movement> _movements = [];

        /// <summary>The area of the last stop.</summary>
        private string _area = "";

        /// <summary>The name of the last stop, for the reason of a problem.</summary>
        private string _place = state.Place ?? "vehicle";

        /// <summary>Follows the remaining route. Returns the reason when this is not possible.</summary>
        public string? Find()
        {
            if (state.Place is not string name)
            {
                _stops.Add(TripOf(vehicle?.Work ?? throw new InvalidOperationException(
                    $"The part {_part.Name} is at no place and on no vehicle.")));
                return AddProcesses() ?? AddEnd();
            }

            Place start = places.Named(name);
            _area = start.Area;
            _stops.Add(StopAt(start));
            bool isAtEnd = start.Type == state.EndType && !state.RemainingSteps.Any();
            return isAtEnd || state.Phase is PartPhase.NotArrived
                ? null
                : LeaveRack(start) ?? AddProcesses() ?? AddEnd();
        }

        public PartRoute ToRoute() => new(
            _part,
            new RouteStart(
                state.ReadyAt,
                _stops[0] switch
                {
                    StartStop => "",
                    TripStop => vehicle?.Name ?? "",
                    _ => state.Place ?? "",
                },
                IsInProcess: state.Place != _part.Start || state.StepsDone > 0),
            _stops,
            _movements,
            [.. Stays()],
            [.. Limits()]);

        /// <summary>Returns the transport that has the part now.</summary>
        private TripStop TripOf(VehicleWork work)
        {
            _area = work.EndArea;
            TimeSpan duration = work.Task is VehicleTask.Drive
                ? run.Fleet?.TripTime(work.StartArea, work.EndArea) ?? TimeSpan.Zero
                : TimeSpan.Zero;
            return new TripStop(work.StartArea, work.EndArea, PlanTime.RoundUp(duration));
        }

        /// <summary>Returns the stop for the place where the part is now.</summary>
        private Stop StopAt(Place place) => place.Type switch
        {
            PlaceType.Machine => StopFor(
                [run.Machines.Single(machine => machine.Name == place.Name)], []),
            PlaceType.Transfer => new TransferStop(place.Name),
            _ => new StartStop(place),
        };

        /// <summary>An arm does not reach a cell, so a storage robot does the first movement.</summary>
        private string? LeaveRack(Place start)
        {
            if (start.Type is not PlaceType.Storage)
            {
                return null;
            }

            if (places.RobotFor(_part, start) is not StorageRobot robot)
            {
                return $"No storage robot can take the part {_part.Name} from the place {start.Name}.";
            }

            Add(robot, robot.PlannedMove, new TransferStop(robot.Outgoing));
            _place = robot.Outgoing;
            return null;
        }

        private string? AddProcesses()
        {
            foreach (RouteStep step in state.RemainingSteps)
            {
                ProcessProgram? program = run.Programs.FirstOrDefault(
                    program => program.MachineType == step.MachineType
                        && program.Number == step.Program);
                Machine[] machines = MachinesFor(step);
                if (machines.Length == 0 || program is null)
                {
                    return $"No machine can do the step {step.MachineType} {step.Program} "
                        + $"of the part {_part.Name}.";
                }

                if (_stops[^1] is ProcessStop last && last.MachineType == step.MachineType)
                {
                    // The part stays in the machine for the next program.
                    _stops[^1] = StopFor(last.Machines, [.. last.Programs, program]);
                    continue;
                }

                if (GoTo(machines[0].Area, StopFor(machines, [program])) is string problem)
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
            if (places.TakeEnd(state, _area) is not PlaceGroup end)
            {
                return state.Phase is PartPhase.Rejected
                    ? $"There is no free reject place for the part {_part.Name}."
                    : $"There is no free place for the part {_part.Name}.";
            }

            if (run.StorageRobots.FirstOrDefault(robot => robot.Name == end.Robot)
                is not StorageRobot robot)
            {
                return GoTo(end.Area, new EndStop(end));
            }

            bool isAtRobot = _stops[^1] is TransferStop transfer && transfer.Place == robot.Incoming;
            if (!isAtRobot
                && GoTo(end.Area, new TransferStop(robot.Incoming)) is string problem)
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
                    && machine.AcceptedTypes.Contains(_part.Type)
                    && places.CanGoTo(_part, _area, machine.Area)),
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
                    return $"No vehicle can take the part {_part.Name} from the area {_area} "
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
            if (places.ArmFor(_part, _area) is not Arm arm)
            {
                return $"No arm can take the part {_part.Name} from the place {_place}.";
            }

            Add(arm, run.PlannedArmMove, to);
            return _movements[^1] is { MustWait: true, CanWait: false }
                ? $"The area {_area} has no place for the part {_part.Name} between two vehicles."
                : null;
        }

        private void Add(Device device, TimeSpan duration, Stop to)
        {
            bool canWait = device is Arm
                && _stops[^1] is not StartStop
                && to is not EndStop
                && run.Places.Any(
                    place => place.Type is PlaceType.Waiting && place.Area == _area);
            _movements.Add(new Movement(
                _area,
                device.Name,
                PlanTime.RoundUp(duration),
                canWait,
                MustWait: _stops[^1] is TripStop && to is TripStop));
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

        /// <summary>A limit can start before the plan, at the end of the last process that started.
        /// </summary>
        private IEnumerable<RouteLimit> Limits()
        {
            int? before = null;
            bool isAfterLimit = false;
            int first = 0;
            if (state.LastProcess is DoneProcess done)
            {
                string type = run.Machines.Single(machine => machine.Name == done.Machine).Type;
                // The first stop can have more programs in the same machine. If not, it does not count.
                first = _stops.FindIndex(stop => stop is ProcessStop { Programs.Count: > 0 });
                if (first < 0)
                {
                    yield break;
                }

                TimeLimit? active = state.Place == done.Machine && first == 0
                    ? null
                    : LimitBetween(type, (ProcessStop)_stops[first]);
                // The plan cannot change a wait that is over.
                if (active is not null && first > 0)
                {
                    yield return new RouteLimit(
                        0, first, active, CanStartLater: false, TimeSpan.Zero, PlanTime.RoundDown(done.End));
                }

                (before, isAfterLimit) = (first, active is not null);
                first++;
            }

            for (int index = first; index < _stops.Count; index++)
            {
                if (_stops[index] is not ProcessStop process)
                {
                    continue;
                }

                TimeLimit? found = null;
                if (before is int from)
                {
                    var last = (ProcessStop)_stops[from];
                    found = LimitBetween(last.MachineType, process);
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

        private TimeLimit? LimitBetween(string machineType, ProcessStop next) =>
            run.TimeLimits.FirstOrDefault(
                limit => limit.After == machineType && limit.Before == next.MachineType);
    }
}
