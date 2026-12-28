using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Planning;

/// <summary>The most simple planner: one part after the other, and one step at a time.</summary>
internal static class SequencePlanner
{
    public static PlanningResult MakePlan(RunFile run, TimeSpan start)
    {
        Draft draft = new(run, start);
        foreach (Part part in run.Parts)
        {
            if (draft.AddPart(part) is string problem)
            {
                return new PlanningResult.NotPossible(problem);
            }
        }

        return new PlanningResult.Found(draft.Steps);
    }

    /// <summary>A plan that is not complete, with the place of each part after the last step.</summary>
    private sealed class Draft(RunFile run, TimeSpan start)
    {
        private readonly HashSet<string> _usedPlaces = [.. run.Parts.Select(part => part.Start)];
        private readonly Dictionary<string, Place> _places =
            run.Places.ToDictionary(place => place.Name);

        /// <summary>The area of each vehicle. All vehicles are free between two parts.</summary>
        private readonly List<string> _vehicleAreas =
        [
            .. from vehicle in run.Fleet?.Vehicles ?? []
               join place in run.Places on vehicle.Start equals place.Name
               select place.Area,
        ];

        private TimeSpan _time = start;

        public List<PlannedStep> Steps { get; } = [];

        /// <summary>Adds the full way of a part. Returns the reason when this is not possible.</summary>
        public string? AddPart(Part part)
        {
            Place place = _places[part.Start];
            foreach (RouteStep step in part.Steps)
            {
                Machine? machine = MachineFor(part, step, place.Area);
                ProcessProgram? program = run.Programs.FirstOrDefault(
                    program => program.MachineType == step.MachineType
                        && program.Number == step.Program);
                if (machine is null || program is null)
                {
                    return $"No machine can do the step {step.MachineType} {step.Program} "
                        + $"of the part {part.Name}.";
                }

                if (Bring(part, place, _places[machine.Name]) is string problem)
                {
                    return problem;
                }

                place = _places[machine.Name];
                Add(program.Duration, (number, start, end) => new ProcessStep(
                    number, part.Name, machine.Name, start, end, program.Number));
            }

            if (place.Type == part.EndType)
            {
                return null;
            }

            return EndFor(part, place.Area) is Place target
                ? Bring(part, place, target)
                : $"There is no free place for the part {part.Name}.";
        }

        /// <summary>
        /// Selects the free place where a part ends. The part stays in its area when this is
        /// possible. In a rack, it is the cell with the shortest way from the two transfer places.
        /// </summary>
        private Place? EndFor(Part part, string area) =>
            run.Places
                .Where(place => place.Type == part.EndType
                    && !_usedPlaces.Contains(place.Name)
                    && CanEndAt(part, area, place))
                .OrderBy(place => place.Area != area)
                .ThenBy(place => RobotFor(part, place) is StorageRobot robot
                    ? WayLength(robot, place)
                    : 0)
                .FirstOrDefault();

        /// <summary>A transport can take a part to a cell or a bay place in a different area. A waiting
        /// place is only for the parts that are in its area.</summary>
        private bool CanEndAt(Part part, string area, Place place) => place.Type switch
        {
            PlaceType.Storage => RobotFor(part, place) is not null
                && CanGoTo(part, area, place.Area),
            PlaceType.Bay => CanGoTo(part, area, place.Area),
            _ => place.Area == area,
        };

        /// <summary>The length of the way into the cell and out of it again. Two cells at the same
        /// distance have the same length, also when the numbers are not exact.</summary>
        private double WayLength(StorageRobot robot, Place cell)
        {
            double length = Distance(_places[robot.Incoming], cell)
                + Distance(cell, _places[robot.Outgoing]);
            return Math.Round(length, 3);
        }

        private static double Distance(Place from, Place to) => Math.Sqrt(
            Math.Pow(to.X - from.X, 2) + Math.Pow(to.Y - from.Y, 2) + Math.Pow(to.Z - from.Z, 2));

        /// <summary>
        /// Selects the machine for a step. A part stays in its area when this is possible. If not, the
        /// first area with a machine and an arm for the part is the next one.
        /// </summary>
        private Machine? MachineFor(Part part, RouteStep step, string area) =>
            run.Machines
                .Where(machine => machine.Type == step.MachineType
                    && machine.AcceptedTypes.Contains(part.Type)
                    && CanGoTo(part, area, machine.Area))
                .OrderBy(machine => machine.Area != area)
                .FirstOrDefault();

        private bool CanGoTo(Part part, string fromArea, string toArea) =>
            fromArea == toArea || (run.Fleet is not null && ArmFor(part, toArea) is not null);

        /// <summary>Returns the storage robot that can move a part into a cell and out of it.</summary>
        private StorageRobot? RobotFor(Part part, Place cell) => run.StorageRobots.FirstOrDefault(
            robot => robot.AcceptedTypes.Contains(part.Type)
                && robot.Cells.Any(other => other.Place == cell.Name));

        private Arm? ArmFor(Part part, string area) => run.Arms.FirstOrDefault(
            arm => arm.Area == area && arm.AcceptedTypes.Contains(part.Type));

        /// <summary>Adds all steps that take a part from one place to a different one.</summary>
        private string? Bring(Part part, Place from, Place to)
        {
            if (from == to)
            {
                return null;
            }

            _ = _usedPlaces.Remove(from.Name);
            _ = _usedPlaces.Add(to.Name);
            // An arm does not reach a cell, so a storage robot does the first or the last movement.
            Place start = from;
            if (from.Type is PlaceType.Storage)
            {
                if (RobotFor(part, from) is not StorageRobot robot)
                {
                    return $"No storage robot can take the part {part.Name} "
                        + $"from the place {from.Name}.";
                }

                start = _places[robot.Outgoing];
                UseRack(part, robot, StorageTask.Retrieve, from, start);
            }

            StorageRobot? endRobot = to.Type is PlaceType.Storage ? RobotFor(part, to) : null;
            Place end = endRobot is null ? to : _places[endRobot.Incoming];
            string? problem = start.Area == end.Area
                ? Move(part, start.Area, start.Name, end.Name)
                : Transport(part, start, end);
            if (endRobot is not null)
            {
                UseRack(part, endRobot, StorageTask.Store, end, to);
            }

            return problem;
        }

        private void UseRack(
            Part part, StorageRobot robot, StorageTask task, Place from, Place to)
        {
            Cell cell = robot.Cells.Single(cell => cell.Place == from.Name || cell.Place == to.Name);
            Add(robot.PlannedMove, (number, start, end) => new StorageStep(
                number, part.Name, robot.Name, start, end, from.Name, to.Name, task, cell.Row,
                cell.Column));
        }

        private string? Transport(Part part, Place from, Place to)
        {
            // A vehicle that is in the area is there first.
            int vehicle = Math.Max(0, _vehicleAreas.IndexOf(from.Area));
            if (run.Fleet is not Fleet fleet
                || TripTime(fleet, _vehicleAreas[vehicle], from.Area) is not TimeSpan emptyTrip
                || TripTime(fleet, from.Area, to.Area) is not TimeSpan trip)
            {
                return $"No vehicle can take the part {part.Name} from the area {from.Area} "
                    + $"to the area {to.Area}.";
            }

            _vehicleAreas[vehicle] = to.Area;
            Order(TransportTask.BringVehicle, emptyTrip);
            if (Move(part, from.Area, from.Name, null) is string startProblem)
            {
                return startProblem;
            }

            Order(TransportTask.Drive, trip);
            if (Move(part, to.Area, null, to.Name) is string endProblem)
            {
                return endProblem;
            }

            // The vehicle does not move for this task.
            Order(TransportTask.ReleaseVehicle, TimeSpan.Zero);
            return null;

            void Order(TransportTask task, TimeSpan duration) =>
                Add(duration, (number, start, end) => new TransportStep(
                    number, part.Name, fleet.Manager.Name, start, end, task, from.Area, to.Area));
        }

        private static TimeSpan? TripTime(Fleet fleet, string startArea, string endArea) =>
            startArea == endArea
                ? TimeSpan.Zero
                : fleet.PlannedTransports.FirstOrDefault(
                    trip => trip.StartArea == startArea && trip.EndArea == endArea)?.Duration;

        /// <summary>Adds a movement of the arm in an area. An empty place is the vehicle.</summary>
        private string? Move(Part part, string area, string? from, string? to)
        {
            if (ArmFor(part, area) is not Arm arm)
            {
                return $"No arm can take the part {part.Name} from the place {from ?? "vehicle"}.";
            }

            Add(run.PlannedArmMove, (number, start, end) => new MoveStep(
                number, part.Name, arm.Name, start, end, from, to));
            return null;
        }

        private void Add(TimeSpan duration, Func<int, TimeSpan, TimeSpan, PlannedStep> make)
        {
            TimeSpan end = _time + duration;
            Steps.Add(make(Steps.Count + 1, _time, end));
            _time = end;
        }
    }
}
