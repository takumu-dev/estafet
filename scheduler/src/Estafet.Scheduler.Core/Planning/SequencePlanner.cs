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

            Place? target = run.Places.FirstOrDefault(
                target => target.Type == part.EndType
                    && target.Area == place.Area
                    && !_usedPlaces.Contains(target.Name));
            return target is null
                ? $"There is no free place for the part {part.Name}."
                : Bring(part, place, target);
        }

        /// <summary>
        /// Selects the machine for a step. A part stays in its area when this is possible. If not, the
        /// first area with a machine and an arm for the part is the next one.
        /// </summary>
        private Machine? MachineFor(Part part, RouteStep step, string area) =>
            run.Machines
                .Where(machine => machine.Type == step.MachineType
                    && machine.AcceptedTypes.Contains(part.Type)
                    && (machine.Area == area
                        || (run.Fleet is not null && ArmFor(part, machine.Area) is not null)))
                .OrderBy(machine => machine.Area != area)
                .FirstOrDefault();

        private Arm? ArmFor(Part part, string area) => run.Arms.FirstOrDefault(
            arm => arm.Area == area && arm.AcceptedTypes.Contains(part.Type));

        /// <summary>Adds all steps that take a part from one place to a different one.</summary>
        private string? Bring(Part part, Place from, Place to)
        {
            if (from == to)
            {
                return null;
            }

            string? problem = from.Area == to.Area
                ? Move(part, from.Area, from.Name, to.Name)
                : Transport(part, from, to);
            _ = _usedPlaces.Remove(from.Name);
            _ = _usedPlaces.Add(to.Name);
            return problem;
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
