using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Planning;

/// <summary>Writes the steps of a schedule. It also selects the waiting places and the end places,
/// because each free one is equally good for the times.</summary>
internal sealed class StepWriter
{
    private readonly PlanningProblem _problem;
    private readonly Schedule _schedule;
    private readonly PlaceKeeper _places;

    /// <summary>The steps without their numbers, with their rank between steps that start together.
    /// </summary>
    private readonly List<(PlannedStep Step, int Rank)> _steps = [];

    private StepWriter(PlanningProblem problem, Schedule schedule)
    {
        _problem = problem;
        _schedule = schedule;
        _places = new PlaceKeeper(problem, schedule);
    }

    /// <summary>Returns the steps in the sequence of their start.</summary>
    public static IReadOnlyList<PlannedStep> Write(PlanningProblem problem, Schedule schedule)
    {
        StepWriter writer = new(problem, schedule);
        for (int part = 0; part < problem.Routes.Count; part++)
        {
            writer.AddPart(problem.Routes[part], schedule.Parts[part]);
        }

        writer.AddCalls();
        return
        [
            .. writer._steps
                .OrderBy(entry => entry.Step.Start)
                .ThenBy(entry => entry.Rank)
                .Select((entry, index) => entry.Step with { Number = index + 1 }),
        ];
    }

    private void AddPart(PartRoute route, ScheduledPart times)
    {
        for (int index = 0; index < route.Movements.Count; index++)
        {
            Movement movement = route.Movements[index];
            (TimeSpan leave, TimeSpan arrive) = times.Movements[index];
            string? from = NameOf(route, times, index);
            string? to = NameOf(route, times, index + 1);
            if (leave == arrive)
            {
                AddMovement(route.Part, movement, leave, from, to);
            }
            else
            {
                string waiting = _places.WaitingPlace(route, index);
                AddMovement(route.Part, movement, leave, from, waiting);
                AddMovement(route.Part, movement, arrive, waiting, to);
            }

            switch (route.Stops[index + 1])
            {
                case ProcessStop process:
                    AddProcesses(route, times, index + 1, process);
                    break;
                case TripStop trip:
                    AddTrip(route, times, index + 1, trip);
                    break;
                default:
                    break;
            }
        }
    }

    /// <summary>Returns the place of a part at a stop, or null for a vehicle.</summary>
    private string? NameOf(PartRoute route, ScheduledPart times, int stop) =>
        route.Stops[stop] switch
        {
            StartStop start => start.Place.Name,
            TransferStop transfer => transfer.Place,
            ProcessStop => times.Selected[stop],
            EndStop => _places.EndPlace(route),
            _ => null,
        };

    private void AddMovement(Part part, Movement movement, TimeSpan start, string? from, string? to)
    {
        StorageRobot? robot = _problem.Run.StorageRobots.FirstOrDefault(
            robot => robot.Name == movement.Device);
        if (robot is null)
        {
            Add(new MoveStep(
                0, part.Name, movement.Device, start, start + _problem.Run.PlannedArmMove, from, to));
            return;
        }

        Cell cell = robot.Cells.Single(cell => cell.Place == from || cell.Place == to);
        Add(new StorageStep(
            0,
            part.Name,
            robot.Name,
            start,
            start + robot.PlannedMove,
            from,
            to,
            cell.Place == to ? StorageTask.Store : StorageTask.Retrieve,
            cell.Row,
            cell.Column));
    }

    /// <summary>
    /// The programs start immediately. When a time limit starts at the end of the last one, this one
    /// starts later if the part would wait too long after it.
    /// </summary>
    private void AddProcesses(PartRoute route, ScheduledPart times, int stop, ProcessStop process)
    {
        RouteLimit? limit = route.Limits.FirstOrDefault(limit => limit.From == stop);
        TimeSpan start = times.Movements[stop - 1].Arrive + route.Movements[stop - 1].Duration;
        foreach ((int index, ProcessProgram program) in process.Programs.Index())
        {
            bool startsLimit = limit is not null && index == process.Programs.Count - 1;
            if (startsLimit && limit is RouteLimit { To: int to })
            {
                TimeSpan next = times.Movements[to - 1].Arrive + route.Movements[to - 1].Duration;
                TimeSpan latest = times.Movements[stop].Leave - program.Duration;
                TimeSpan wanted = next - limit.Limit.Planned - program.Duration;
                start = Latest(start, wanted < latest ? wanted : latest);
            }

            TimeSpan end = start + program.Duration;
            Add(new ProcessStep(
                0, route.Part.Name, times.Selected[stop], start, end, program.Number, startsLimit));
            start = end;
        }
    }

    private void AddTrip(PartRoute route, ScheduledPart times, int stop, TripStop trip)
    {
        TimeSpan load = times.Movements[stop - 1].Arrive + route.Movements[stop - 1].Duration;
        TimeSpan unload = times.Movements[stop].Leave + route.Movements[stop].Duration;
        PlannedTransport planned = _problem.Run.Fleet!.PlannedTransports.First(
            way => way.StartArea == trip.StartArea && way.EndArea == trip.EndArea);
        TransportStep drive = new(
            0,
            route.Part.Name,
            _problem.Run.Fleet.Manager.Name,
            load,
            load + planned.Duration,
            TransportTask.Drive,
            trip.StartArea,
            trip.EndArea,
            times.Selected[stop]);
        Add(drive);
        // The vehicle does not move for this task.
        Add(
            drive with { Task = TransportTask.ReleaseVehicle, Start = unload, End = unload },
            rank: 0);
    }

    /// <summary>
    /// Adds the first task of each transport. A vehicle goes to its next part immediately when it is
    /// free, so that a small delay of the vehicle does not delay the plan.
    /// </summary>
    private void AddCalls()
    {
        TransportStep[] releases =
        [
            .. _steps.Select(entry => entry.Step)
                .OfType<TransportStep>()
                .Where(step => step.Task is TransportTask.ReleaseVehicle)
                .OrderBy(step => step.Start),
        ];
        foreach (TransportStep release in releases)
        {
            TransportStep? before = releases.LastOrDefault(
                other => other.Vehicle == release.Vehicle && other.Start < release.Start);
            // A part has one transport at a time.
            TransportStep? samePart = releases.LastOrDefault(
                other => other.Part == release.Part && other.Start < release.Start);
            string area = before?.EndArea
                ?? _problem.AreaOf(_problem.Vehicles.Single(entry => entry.Name == release.Vehicle));
            TimeSpan start = Latest(before?.Start ?? TimeSpan.Zero, samePart?.Start ?? TimeSpan.Zero);
            TimeSpan duration = area == release.StartArea
                ? TimeSpan.Zero
                : _problem.Run.Fleet!.PlannedTransports.First(
                    way => way.StartArea == area && way.EndArea == release.StartArea).Duration;
            Add(
                release with
                {
                    Task = TransportTask.BringVehicle,
                    Start = start,
                    End = start + duration,
                },
                rank: 1);
        }
    }

    /// <summary>Steps with no duration come first, because a different step can wait for them.</summary>
    private void Add(PlannedStep step, int rank = 2) => _steps.Add((step, rank));

    private static TimeSpan Latest(TimeSpan one, TimeSpan other) => one > other ? one : other;

    /// <summary>Selects a place for each part that waits or ends. The schedule never has more parts than
    /// places, so there is always a free one.</summary>
    private sealed class PlaceKeeper
    {
        private readonly PlanningProblem _problem;

        /// <summary>When each place is free again.</summary>
        private readonly Dictionary<string, TimeSpan> _freeAt = [];
        private readonly Dictionary<(string Part, int Movement), string> _waiting = [];
        private readonly Dictionary<string, string> _ends = [];

        public PlaceKeeper(PlanningProblem problem, Schedule schedule)
        {
            _problem = problem;
            List<(TimeSpan Start, Action Select)> uses = [];
            foreach ((PartRoute route, ScheduledPart times) in problem.Routes.Zip(schedule.Parts))
            {
                if (route.Stops[0] is StartStop start)
                {
                    _freeAt[start.Place.Name] = route.Movements.Count == 0
                        ? TimeSpan.MaxValue
                        : times.Movements[0].Leave + route.Movements[0].Duration;
                }

                for (int index = 0; index < route.Movements.Count; index++)
                {
                    Movement movement = route.Movements[index];
                    MovementTimes use = times.Movements[index];
                    if (use.Waits)
                    {
                        (string, int) key = (route.Part.Name, index);
                        uses.Add((
                            use.Leave,
                            () => _waiting[key] = Take(
                                WaitingPlaces(movement.Area), use.Leave, use.Arrive + movement.Duration)));
                    }
                }

                if (route.Stops[^1] is EndStop end)
                {
                    TimeSpan arrive = times.Movements[^1].Arrive;
                    uses.Add((
                        arrive,
                        () => _ends[route.Part.Name] =
                            Take(EndPlaces(end.Places), arrive, TimeSpan.MaxValue)));
                }
            }

            foreach ((_, Action select) in uses.OrderBy(use => use.Start))
            {
                select();
            }
        }

        public string WaitingPlace(PartRoute route, int movement) => _waiting[(route.Part.Name, movement)];

        public string EndPlace(PartRoute route) => _ends[route.Part.Name];

        private string Take(IEnumerable<Place> places, TimeSpan start, TimeSpan end)
        {
            string name = places.First(
                place => _freeAt.GetValueOrDefault(place.Name) <= start).Name;
            _freeAt[name] = end;
            return name;
        }

        private IEnumerable<Place> WaitingPlaces(string area) => _problem.Run.Places.Where(
            place => place.Type is PlaceType.Waiting && place.Area == area);

        /// <summary>In a rack, the first place is the cell with the shortest way from the two transfer
        /// places.</summary>
        private IEnumerable<Place> EndPlaces(PlaceGroup group)
        {
            IReadOnlyList<Place> places = _problem.EndPlaces[group];
            StorageRobot? robot = _problem.Run.StorageRobots.FirstOrDefault(
                robot => robot.Name == group.Robot);
            return robot is null ? places : places.OrderBy(cell => WayLength(robot, cell));
        }

        /// <summary>The length of the way into the cell and out of it again. Two cells at the same
        /// distance have the same length, also when the numbers are not exact.</summary>
        private double WayLength(StorageRobot robot, Place cell)
        {
            double length = Distance(PlaceNamed(robot.Incoming), cell)
                + Distance(cell, PlaceNamed(robot.Outgoing));
            return Math.Round(length, 3);
        }

        private Place PlaceNamed(string name) =>
            _problem.Run.Places.Single(place => place.Name == name);

        private static double Distance(Place from, Place to) => Math.Sqrt(
            Math.Pow(to.X - from.X, 2) + Math.Pow(to.Y - from.Y, 2) + Math.Pow(to.Z - from.Z, 2));
    }
}
