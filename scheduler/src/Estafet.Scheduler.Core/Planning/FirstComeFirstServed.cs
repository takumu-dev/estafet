namespace Estafet.Scheduler.Planning;

/// <summary>How careful the rule is.</summary>
/// <param name="PartsInProcess">How many parts can be on their way at the same time.</param>
/// <param name="ExtraWait">A process before a time limit starts only when the next machine is probably
/// free in this time after the process. Without a value, it always starts.</param>
internal sealed record RuleSettings(int PartsInProcess, TimeSpan? ExtraWait = null);

/// <summary>
/// A simple rule, as a factory without a planner has it: when a device is free, it takes the part that
/// waited for the longest time. The rule goes forward in time and never changes a decision. It can also
/// start in the middle of a run.
/// </summary>
internal sealed class FirstComeFirstServed
{
    /// <summary>The time of something that has no end yet.</summary>
    private static readonly TimeSpan _open = TimeSpan.MaxValue;

    private readonly PlanningProblem _problem;
    private readonly RuleSettings _settings;
    private readonly PartProgress[] _parts;
    private readonly VehicleUse[] _vehicles;

    /// <summary>When each device and each place for one part is free again.</summary>
    private readonly Dictionary<string, TimeSpan> _freeAt = [];

    /// <summary>How many more parts can come into each area, and to each group of end places.</summary>
    private readonly Dictionary<string, int> _areaSpace;
    private readonly Dictionary<PlaceGroup, int> _endSpace;

    /// <summary>What happens at a later time.</summary>
    private readonly PriorityQueue<Action, TimeSpan> _events = new();
    private TimeSpan _now;

    private FirstComeFirstServed(PlanningProblem problem, RuleSettings settings)
    {
        _problem = problem;
        _settings = settings;
        _parts = [.. problem.Routes.Select((route, index) => new PartProgress(route, index))];
        _vehicles = [.. problem.Vehicles.Select(vehicle => new VehicleUse(vehicle))];
        _areaSpace = problem.AreaLimits.ToDictionary();
        foreach (Stay stay in problem.Routes.SelectMany(route => route.Stays))
        {
            _areaSpace[stay.Area] -= stay.First is null ? 1 : 0;
        }

        _endSpace = problem.EndPlaces.ToDictionary(
            group => group.Key,
            group => group.Value.Count - problem.Routes.Count(
                route => route.Stops[0] is StartStop start && group.Value.Contains(start.Place)));
        TakeUsedThings();
    }

    /// <summary>Returns the complete schedule, or null when the parts block each other.</summary>
    public static Schedule? MakeSchedule(PlanningProblem problem, RuleSettings settings) =>
        new FirstComeFirstServed(problem, settings).Follow();

    /// <summary>Some parts, devices and vehicles are in use when the plan starts.</summary>
    private void TakeUsedThings()
    {
        foreach ((string name, TimeSpan time) in _problem.State.FreeAt)
        {
            _freeAt[name] = time;
            LookAgainAt(time);
        }

        foreach (VehicleUse vehicle in _vehicles)
        {
            LookAgainAt(vehicle.FreeAt);
        }

        foreach (PartProgress part in _parts.Where(part => !part.IsAtEnd))
        {
            LookAgainAt(part.Ready);
            if (part.Holder.Length > 0)
            {
                _freeAt[part.Holder] = _open;
            }

            if (_vehicles.FirstOrDefault(vehicle => vehicle.Part == part.Route.Part.Name)
                is VehicleUse vehicle)
            {
                part.Vehicle = vehicle;
                part.VehicleComes = vehicle.FreeAt;
                vehicle.FreeAt = _open;
            }
        }
    }

    private Schedule? Follow()
    {
        do
        {
            while (_parts
                .Where(part => !part.IsAtEnd && part.Ready <= _now)
                .OrderBy(part => part.Ready)
                .ThenBy(part => part.Index)
                .Any(Continue))
            {
                // One more thing started, so the part that waits for the longest time is next again.
            }
        }
        while (GoToNextEvent() || _parts.Any(LeaveWithoutVehicle));
        return _parts.All(part => part.IsAtEnd)
            ? new Schedule([.. _parts.Select(part => part.ToScheduledPart())])
            : null;
    }

    private bool GoToNextEvent()
    {
        if (!_events.TryPeek(out _, out TimeSpan next))
        {
            return false;
        }

        _now = next;
        while (_events.TryPeek(out _, out TimeSpan time) && time == _now)
        {
            _events.Dequeue()();
        }

        return true;
    }

    /// <summary>Starts the next thing for a part. Returns false when it must wait.</summary>
    private bool Continue(PartProgress part)
    {
        if (!part.IsInProcess
            && _parts.Count(other => other.IsInProcess) >= _settings.PartsInProcess)
        {
            return false;
        }

        if (part.Movement.MustWait && !part.Waits)
        {
            return IsFree(part.Movement.Device) && PutAway(part);
        }

        if (part.Next is TripStop trip && part.Vehicle is null)
        {
            return CallVehicle(part, trip);
        }

        if (!IsFree(part.Movement.Device))
        {
            return false;
        }

        if (TargetOf(part) is string target)
        {
            return Bring(part, target);
        }

        return part.CanWait && IsNecessaryForOthers(part) && PutAway(part);
    }

    /// <summary>Puts a part into a waiting place, although it needs a vehicle next. This is necessary only
    /// when nothing else can continue, because all vehicles wait for parts that need its machine.
    /// </summary>
    private bool LeaveWithoutVehicle(PartProgress part) =>
        part.Next is TripStop
        && part.Vehicle is null
        && IsFree(part.Movement.Device)
        && part.CanWait
        && IsNecessaryForOthers(part)
        && PutAway(part);

    private bool IsFree(string name) => _freeAt.GetValueOrDefault(name) <= _now;

    /// <summary>A vehicle comes only when there is a place for the part at the end of the trip. If not, it
    /// would wait with the part, and could block the parts that must leave.</summary>
    private bool CallVehicle(PartProgress part, TripStop trip)
    {
        // A vehicle that the part does not need any more must leave first.
        if (_problem.Vehicles.Any(vehicle => vehicle.Work is { Task: VehicleTask.Leave } work
            && work.Part == part.Route.Part.Name
            && vehicle.FreeAt > _now))
        {
            return false;
        }

        (VehicleUse? vehicle, TimeSpan? empty) = _vehicles
            .Where(vehicle => vehicle.FreeAt <= _now)
            .Select(vehicle => (vehicle, Empty: _problem.EmptyTrip(vehicle.Area, trip.StartArea)))
            .Where(choice => choice.Empty is not null)
            .OrderBy(choice => choice.Empty)
            .FirstOrDefault();
        if (vehicle is null || empty is not TimeSpan duration || !Reserve(part, part.Stop + 1))
        {
            return false;
        }

        part.IsInProcess = true;
        part.Vehicle = vehicle;
        vehicle.FreeAt = _open;
        vehicle.Area = trip.EndArea;
        part.VehicleComes = _now + duration;
        LookAgainAt(part.VehicleComes);
        return true;
    }

    /// <summary>Takes the places that a movement needs, if it does not have them already.</summary>
    private bool Reserve(PartProgress part, int movement)
    {
        if (part.Reserved.Contains(movement))
        {
            return true;
        }

        Stay? stay = part.Route.Stays.FirstOrDefault(stay => stay.First == movement);
        PlaceGroup? end = (part.Route.Stops[movement + 1] as EndStop)?.Places;
        if ((stay is not null && _areaSpace[stay.Area] == 0) || (end is not null && _endSpace[end] == 0))
        {
            return false;
        }

        if (stay is not null)
        {
            _areaSpace[stay.Area]--;
        }

        if (end is not null)
        {
            _endSpace[end]--;
        }

        return part.Reserved.Add(movement);
    }

    /// <summary>Returns what takes the part at its next stop, or null when the part must wait.</summary>
    private string? TargetOf(PartProgress part) => part.Next switch
    {
        ProcessStop process => MustWait(part, process)
            ? null
            : process.Machines.Select(machine => machine.Name).FirstOrDefault(IsFree),
        TransferStop transfer => IsFree(transfer.Place) ? transfer.Place : null,
        TripStop => part.VehicleComes <= _now ? part.Vehicle?.Name : null,
        EndStop => "",
        _ => throw new NotSupportedException($"A part cannot go to the stop {part.Next}."),
    };

    /// <summary>A process does not start when the part would then wait too long for the next one.</summary>
    private bool MustWait(PartProgress part, ProcessStop process)
    {
        if (_settings.ExtraWait is not TimeSpan extra
            || part.Route.Limits.FirstOrDefault(limit => limit.From == part.Stop + 1)
                is not RouteLimit limit)
        {
            return false;
        }

        var next = (ProcessStop)part.Route.Stops[limit.To];
        TimeSpan work = _parts.Aggregate(
            TimeSpan.Zero, (sum, other) => sum + WorkFor(other, next.MachineType));
        return work / next.Machines.Count > process.Duration + extra;
    }

    /// <summary>The time that the machines of a type need for a part that must be there soon.</summary>
    private TimeSpan WorkFor(PartProgress part, string machineType)
    {
        if (part.Route.Stops[part.Stop] is ProcessStop now && now.MachineType == machineType)
        {
            return part.Ready > _now ? part.Ready - _now : TimeSpan.Zero;
        }

        RouteLimit? limit = part.Route.Limits.FirstOrDefault(
            limit => limit.From <= part.Stop && part.Stop < limit.To);
        return limit is not null
            && part.Route.Stops[limit.To] is ProcessStop next
            && next.MachineType == machineType
            ? next.Duration + (2 * part.Route.Movements[limit.To].Duration)
            : TimeSpan.Zero;
    }

    /// <summary>Returns true when a part must leave its stop, because a different one needs it. A vehicle
    /// is always necessary.</summary>
    private bool IsNecessaryForOthers(PartProgress part)
    {
        Stop stop = part.Route.Stops[part.Stop];
        return stop is TripStop || _parts.Any(other => other != part
            && !other.IsAtEnd
            && other.Ready <= _now
            && (stop, other.Next) switch
            {
                (ProcessStop here, ProcessStop next) => next.Machines.Contains(
                    here.Machines.Single(machine => machine.Name == part.Holder))
                    && !next.Machines.Any(machine => IsFree(machine.Name)),
                (TransferStop here, TransferStop next) => here.Place == next.Place,
                _ => false,
            });
    }

    /// <summary>Starts the movement to the next stop.</summary>
    private bool Bring(PartProgress part, string target)
    {
        int movement = part.Stop;
        if (!Reserve(part, movement))
        {
            return false;
        }

        TimeSpan end = StartMovement(part);
        if (!part.Waits)
        {
            part.Leave[movement] = _now;
            LeaveStop(part, end);
        }

        part.Arrive[movement] = _now;
        part.Waits = false;
        LeaveArea(part, movement, end);
        part.Stop++;
        part.Holder = target;
        part.Selected[part.Stop] =
            part.Route.Stops[part.Stop] is ProcessStop or TripStop ? target : "";
        if (part.IsAtEnd)
        {
            _events.Enqueue(() => part.IsInProcess = false, end);
        }
        else
        {
            // The place is full from now on, also when the part is still in the arm.
            _freeAt[target] = _open;
        }

        part.Ready = end + part.Route.Stops[part.Stop].Duration;
        LookAgainAt(part.Ready);
        return true;
    }

    /// <summary>Starts the movement to a waiting place.</summary>
    private bool PutAway(PartProgress part)
    {
        if (!Reserve(part, part.Stop))
        {
            return false;
        }

        TimeSpan end = StartMovement(part);
        part.Leave[part.Stop] = _now;
        part.Waits = true;
        LeaveStop(part, end);
        part.Ready = end;
        return true;
    }

    private TimeSpan StartMovement(PartProgress part)
    {
        TimeSpan end = _now + part.Movement.Duration;
        part.IsInProcess = true;
        _freeAt[part.Movement.Device] = end;
        LookAgainAt(end);
        return end;
    }

    /// <summary>The place or the vehicle that has the part now is free at the end of the movement.
    /// </summary>
    private void LeaveStop(PartProgress part, TimeSpan end)
    {
        switch (part.Route.Stops[part.Stop])
        {
            case StartStop { Place: Runs.Place place }:
                if (_problem.EndGroupOf(place) is PlaceGroup group)
                {
                    _events.Enqueue(() => _endSpace[group]++, end);
                }

                break;
            case TripStop when part.Vehicle is VehicleUse vehicle:
                vehicle.FreeAt = end;
                part.Vehicle = null;
                break;
            default:
                _freeAt[part.Holder] = end;
                break;
        }
    }

    private void LeaveArea(PartProgress part, int movement, TimeSpan end)
    {
        foreach (Stay stay in part.Route.Stays.Where(stay => stay.Last == movement))
        {
            _events.Enqueue(() => _areaSpace[stay.Area]++, end);
        }
    }

    /// <summary>Something is ready or free at this time, so a part can perhaps continue.</summary>
    private void LookAgainAt(TimeSpan time) => _events.Enqueue(() => { }, time);

    private sealed class VehicleUse(VehicleState state)
    {
        public string Name { get; } = state.Name;

        /// <summary>The part that the vehicle has at the start, or for which it comes.</summary>
        public string? Part { get; } =
            state.Work is { Task: not VehicleTask.Leave } work ? work.Part : null;

        /// <summary>The area at the end of its transport, or where it is without one.</summary>
        public string Area { get; set; } = state.NextArea;

        public TimeSpan FreeAt { get; set; } = state.FreeAt;
    }

    private sealed class PartProgress(PartRoute route, int index)
    {
        public PartRoute Route { get; } = route;

        public int Index { get; } = index;

        public TimeSpan[] Leave { get; } = new TimeSpan[route.Movements.Count];

        public TimeSpan[] Arrive { get; } = new TimeSpan[route.Movements.Count];

        public string[] Selected { get; } =
            [.. route.Stops.Select((_, stop) => stop == 0 ? route.Start.Holder : "")];

        /// <summary>The number of the stop where the part is, or that it left to wait.</summary>
        public int Stop { get; set; }

        /// <summary>The part is in a waiting place between two stops.</summary>
        public bool Waits { get; set; }

        /// <summary>When the part can go to its next stop.</summary>
        public TimeSpan Ready { get; set; } = route.FirstLeave;

        /// <summary>The name of the machine, the vehicle or the transfer place with the part.</summary>
        public string Holder { get; set; } = route.Start.Holder;

        public bool IsInProcess { get; set; } =
            route.Start.IsInProcess && route.Movements.Count > 0;

        /// <summary>The vehicle that comes for the part or has it.</summary>
        public VehicleUse? Vehicle { get; set; }

        public TimeSpan VehicleComes { get; set; }

        /// <summary>The movements that have their places.</summary>
        public HashSet<int> Reserved { get; } = [];

        public bool IsAtEnd => Stop == Route.Movements.Count;

        public Movement Movement => Route.Movements[Stop];

        public Stop? Next => IsAtEnd ? null : Route.Stops[Stop + 1];

        public bool CanWait => !Waits && Movement.CanWait;

        public ScheduledPart ToScheduledPart() => new(
            [.. Leave.Zip(Arrive, (leave, arrive) => new MovementTimes(leave, arrive))], Selected);
    }
}
