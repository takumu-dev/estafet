using Estafet.Scheduler.Runs;
using Google.OrTools.Sat;

namespace Estafet.Scheduler.Planning;

/// <summary>
/// The rules of the factory for the solver CP-SAT. All times are whole numbers of tenths of a second.
/// Each variable gets its value in the first schedule, because the solver starts from this schedule only
/// when it knows all values.
/// </summary>
internal sealed class ScheduleModel
{
    /// <summary>With more transports than this, the model has only the sequences of transports that are
    /// near to the first schedule. All sequences would make the search too slow.</summary>
    private const int _transportsForAllSequences = 40;

    /// <summary>How many places a transport can move in the sequence of the first schedule.</summary>
    private const int _nearTransports = 20;

    /// <summary>The third goal counts in thousandths of a time unit, so that the cost of a movement can be
    /// small.</summary>
    private const long _timeWeight = 1000;

    private readonly PlanningProblem _problem;
    private readonly PartVariables[] _parts;
    private readonly VehicleModel _vehicles;

    /// <summary>The latest possible end of the plan.</summary>
    private readonly long _horizon;

    /// <summary>The value of each variable in the first schedule.</summary>
    private readonly Dictionary<int, long> _values = [];

    /// <summary>What uses each device and each place for one part.</summary>
    private readonly Dictionary<string, List<IntervalVar>> _uses = [];

    /// <param name="problem">The ways of the parts.</param>
    /// <param name="start">The first schedule.</param>
    /// <param name="stability">The cost of each change of an earlier plan, or null without one.</param>
    public ScheduleModel(PlanningProblem problem, Schedule start, Stability? stability = null)
    {
        _problem = problem;
        long end = problem.Routes.Zip(start.Parts).Max(part => EndOf(part.First, part.Second));
        bool isInTime = problem.Routes.Zip(start.Parts).All(
            part => part.First.Limits.All(limit => WaitFor(part.First, part.Second, limit)
                <= PlanTime.ToUnits(limit.Limit.Planned)));
        // A plan with fewer late parts can be longer than the first one.
        _horizon = isInTime ? end : 2 * end;
        _parts =
        [
            .. problem.Routes.Zip(start.Parts, (route, times) => new PartVariables(this, route, times)),
        ];
        foreach ((string name, TimeSpan time) in problem.State.FreeAt)
        {
            var size = LinearExpr.Constant(PlanTime.ToUnits(time));
            Use(name, Model.NewIntervalVar(LinearExpr.Constant(0), size, size, ""));
        }

        foreach (List<IntervalVar> uses in _uses.Values)
        {
            _ = Model.AddNoOverlap(uses);
        }

        AddAreas();
        AddEndPlaces();
        AddSequenceOfEqualParts();
        _vehicles = new VehicleModel(this, start);
        AddGoal(isInTime, stability);
    }

    public CpModel Model { get; } = new();

    /// <summary>The model has all sequences of the transports, so its best schedule is the best one of
    /// all.</summary>
    public bool HasAllSequences => _vehicles.HasAllSequences;

    /// <summary>Reads the best schedule that the solver found.</summary>
    public Schedule Read(CpSolver solver)
    {
        Dictionary<(int Part, int Stop), string> vehicles = _vehicles.Read(solver);
        return new Schedule([.. _parts.Select((part, index) => part.Read(solver, vehicles, index))]);
    }

    private static long EndOf(PartRoute route, ScheduledPart times) =>
        PlanTime.ToUnits(route.ArrivalAt(route.Movements.Count, times));

    /// <summary>The shortest wait after a process.</summary>
    private static long WaitFor(PartRoute route, ScheduledPart times, RouteLimit limit) =>
        PlanTime.ToUnits(route.ArrivalAt(limit.To, times) - (limit.ProcessEnd
            ?? (limit.CanStartLater
                ? times.Movements[limit.From].Leave
                : route.ArrivalAt(limit.From, times) + limit.ProcessTime)));

    private IntVar NewTime(long value) => Known(Model.NewIntVar(0, _horizon, ""), value);

    private BoolVar NewChoice(bool value) => Known(Model.NewBoolVar(""), value ? 1 : 0);

    private TVar Known<TVar>(TVar variable, long value)
        where TVar : IntVar
    {
        Model.AddHint(variable, value);
        _values.Add(variable.GetIndex(), value);
        return variable;
    }

    private long ValueOf(Moment moment) =>
        (moment.Variable is IntVar variable ? _values[variable.GetIndex()] : 0) + moment.Later;

    /// <summary>Returns the time between two moments, or only sometimes.</summary>
    private IntervalVar Between(Moment start, Moment end, ILiteral? when = null)
    {
        IntVar size = NewTime(Math.Max(0, ValueOf(end) - ValueOf(start)));
        return when is null
            ? Model.NewIntervalVar(start.ToExpression(), size, end.ToExpression(), "")
            : Model.NewOptionalIntervalVar(start.ToExpression(), size, end.ToExpression(), when, "");
    }

    private void Use(string name, IntervalVar use)
    {
        if (!_uses.TryGetValue(name, out List<IntervalVar>? uses))
        {
            _uses[name] = uses = [];
        }

        uses.Add(use);
    }

    /// <summary>An area never has more parts than waiting places.</summary>
    private void AddAreas()
    {
        foreach ((string area, int limit) in _problem.AreaLimits)
        {
            IntervalVar[] stays =
            [
                .. from part in _parts
                   from stay in part.Route.Stays
                   where stay.Area == area
                   select Between(
                       stay.First is int first ? part.Leave(first) : new Moment(null, 0),
                       stay.Last is int last ? part.ArriveEnd(last) : new Moment(null, _horizon),
                       stay.OnlyWhenWaiting ? part.Waits(stay.First!.Value) : null),
            ];
            AddLimit(stays, limit);
        }
    }

    /// <summary>A part that ends in the bay or in a rack needs a place that is empty.</summary>
    private void AddEndPlaces()
    {
        foreach ((PlaceGroup kind, IReadOnlyList<Place> places) in _problem.EndPlaces)
        {
            IEnumerable<IntervalVar> starts =
                from part in _parts
                where part.Route.Stops[0] is StartStop start && places.Contains(start.Place)
                select Between(
                    new Moment(null, 0),
                    part.Route.Movements.Count == 0 ? new Moment(null, _horizon) : part.LeaveEnd(0));
            IEnumerable<IntervalVar> ends =
                from part in _parts
                where part.Route.Stops[^1] is EndStop end && end.Places == kind
                select Between(
                    part.Arrive(part.Route.Movements.Count - 1), new Moment(null, _horizon));
            AddLimit([.. starts, .. ends], places.Count);
        }
    }

    /// <summary>Parts with the same route can change their places in a schedule, and it stays equally
    /// good. Thus one sequence of their first movements is sufficient, and the solver does not look at all
    /// the others.</summary>
    private void AddSequenceOfEqualParts()
    {
        IEnumerable<PartVariables[]> groups = _parts
            .Where(part => part.Route.Movements.Count > 0)
            .GroupBy(part => (
                part.Route.Start,
                StartPlaces: StartOf(part.Route),
                Stops: string.Join(' ', part.Route.Stops.Skip(1).Select(KindOf)),
                Movements: string.Join(' ', part.Route.Movements),
                Limits: string.Join(' ', part.Route.Limits)))
            .Select(group => group.OrderBy(part => ValueOf(part.Leave(0))).ToArray());
        foreach (PartVariables[] parts in groups)
        {
            foreach ((PartVariables first, PartVariables next) in parts.Zip(parts.Skip(1)))
            {
                _ = Model.Add(next.Leave(0).ToExpression() >= first.LeaveEnd(0).ToExpression());
            }
        }
    }

    /// <summary>Two stops with the same text need the same time and the same device. The text of a list
    /// does not show its members, thus the names of the machines are added.</summary>
    private static string KindOf(Stop stop) => stop is ProcessStop process
        ? $"{process.Duration} {string.Join(' ', process.Machines.Select(machine => machine.Name))}"
        : $"{stop}";

    /// <summary>Returns the name of the group of end places that the part leaves. A part that is not at
    /// such a place has its own name, because no other part has the same start.</summary>
    private string StartOf(PartRoute route) => route.Stops[0] is StartStop start
        ? $"{_problem.EndGroupOf(start.Place)} {start.Place.Type} {start.Place.Area}"
        : route.Part.Name;

    private void AddLimit(IntervalVar[] uses, int limit)
    {
        if (uses.Length > limit)
        {
            _ = Model.AddCumulative(limit).AddDemands(uses, uses.Select(_ => 1));
        }
    }

    /// <summary>First the fewest rejected parts, then the fewest late processes, then the shortest total
    /// time with the cost of the changes. A step in one goal is larger than the full range of the goals
    /// after it.</summary>
    private void AddGoal(bool isInTime, Stability? stability)
    {
        IntVar total = Known(
            Model.NewIntVar(PlanTime.ToUnits(ShortestTime.For(_problem)), _horizon, ""),
            _parts.Max(part => ValueOf(part.End)));
        foreach (PartVariables part in _parts)
        {
            _ = Model.Add(total >= part.End.ToExpression());
        }

        List<BoolVar> rejected = [];
        List<BoolVar> late = [];
        foreach (PartVariables part in _parts.Where(part => part.Route.Limits.Count > 0))
        {
            RouteLimit[] limits = [.. part.Route.Limits];
            BoolVar? isRejected = isInTime
                ? null
                : NewChoice(limits.Any(limit => part.ValueOfWait(limit) > Maximum(limit)));
            foreach (RouteLimit limit in limits)
            {
                BoundedLinearExpression isShort =
                    part.Wait(limit) <= PlanTime.ToUnits(limit.Limit.Planned);
                if (isRejected is null)
                {
                    _ = Model.Add(isShort);
                    continue;
                }

                BoolVar isLate = NewChoice(
                    part.ValueOfWait(limit) > PlanTime.ToUnits(limit.Limit.Planned));
                late.Add(isLate);
                Model.Add(isShort).OnlyEnforceIf(isLate.Not());
                Model.Add(part.Wait(limit) <= Maximum(limit)).OnlyEnforceIf(isRejected.Not());
            }

            if (isRejected is not null)
            {
                rejected.Add(isRejected);
            }
        }

        (IntVar Change, long Largest)[] changes =
            stability is null ? [] : [.. ChangesOf(stability.Earlier)];
        long changeWeight = (long)((stability?.Cost ?? 0) * _timeWeight);
        long lateWeight = (_horizon * _timeWeight)
            + (changes.Sum(change => change.Largest) * changeWeight) + 1;
        long rejectedWeight = lateWeight * (late.Count + 1);
        Model.Minimize(
            (LinearExpr.Sum(rejected) * rejectedWeight)
            + (LinearExpr.Sum(late) * lateWeight)
            + (total * _timeWeight)
            + (LinearExpr.Sum(changes.Select(change => change.Change)) * changeWeight));
    }

    /// <summary>Returns how much earlier or later each machine gets its part than in the earlier plan.
    /// The movements between the machines follow these times, so they need no cost.</summary>
    private IEnumerable<(IntVar Change, long Largest)> ChangesOf(
        IReadOnlyList<ScheduledPart?> earlier)
    {
        foreach ((PartVariables part, ScheduledPart? times) in _parts.Zip(earlier))
        {
            foreach (int stop in times is null ? [] : part.Route.ProcessStops)
            {
                Moment arrival = part.ArriveEnd(stop - 1);
                long before = PlanTime.ToUnits(part.Route.ArrivalAt(stop, times!));
                // The earlier plan can be longer than the first schedule of this model.
                long largest = Math.Max(_horizon, before);
                IntVar change = Known(
                    Model.NewIntVar(0, largest, ""), Math.Abs(ValueOf(arrival) - before));
                _ = Model.Add(change >= arrival.ToExpression() - before);
                _ = Model.Add(change >= before - arrival.ToExpression());
                yield return (change, largest);
            }
        }
    }

    private static long Maximum(RouteLimit limit) => PlanTime.ToUnits(limit.Limit.Maximum);

    /// <summary>A time that the solver finds, plus a constant time. Without a variable, it is only the
    /// constant.</summary>
    private sealed record Moment(IntVar? Variable, long Later)
    {
        public LinearExpr ToExpression() => Variable is null
            ? LinearExpr.Constant(Later)
            : Variable + Later;

        public Moment After(long time) => this with { Later = Later + time };
    }

    /// <summary>The times and the choices for one part.</summary>
    private sealed class PartVariables
    {
        private readonly ScheduleModel _owner;
        private readonly IntVar[] _leave;
        private readonly IntVar[] _arrive;
        private readonly BoolVar?[] _waits;

        /// <summary>For each stop with more than one machine, the machine that the solver selects.
        /// </summary>
        private readonly Dictionary<int, BoolVar[]> _machines = [];

        public PartVariables(ScheduleModel owner, PartRoute route, ScheduledPart times)
        {
            _owner = owner;
            Route = route;
            _leave = new IntVar[route.Movements.Count];
            _arrive = new IntVar[route.Movements.Count];
            _waits = new BoolVar?[route.Movements.Count];
            for (int index = 0; index < route.Movements.Count; index++)
            {
                AddMovement(index, times.Movements[index]);
            }

            if (route.Movements.Count == 0)
            {
                return;
            }

            _ = owner.Model.Add(_leave[0] >= PlanTime.ToUnits(route.FirstLeave));
            if (route.Start.Holder.Length > 0)
            {
                owner.Use(route.Start.Holder, owner.Between(new Moment(null, 0), LeaveEnd(0)));
            }

            for (int index = 1; index < route.Movements.Count; index++)
            {
                _ = owner.Model.Add(_leave[index]
                    >= ArriveEnd(index - 1).After(PlanTime.ToUnits(route.Stops[index].Duration))
                        .ToExpression());
                AddStop(index, times.Selected[index]);
            }
        }

        public PartRoute Route { get; }

        public Moment End => Route.Movements.Count == 0
            ? new Moment(null, PlanTime.ToUnits(Route.Start.ReadyAt))
            : ArriveEnd(Route.Movements.Count - 1);

        public Moment Leave(int movement) => new(_leave[movement], 0);

        public Moment LeaveEnd(int movement) => new(_leave[movement], DurationOf(movement));

        public Moment Arrive(int movement) => new(_arrive[movement], 0);

        public Moment ArriveEnd(int movement) => new(_arrive[movement], DurationOf(movement));

        public BoolVar? Waits(int movement) => _waits[movement];

        public LinearExpr Wait(RouteLimit limit) =>
            ArriveEnd(limit.To - 1).ToExpression() - ProcessEnd(limit).ToExpression();

        public long ValueOfWait(RouteLimit limit) =>
            _owner.ValueOf(ArriveEnd(limit.To - 1)) - _owner.ValueOf(ProcessEnd(limit));

        public ScheduledPart Read(
            CpSolver solver, Dictionary<(int Part, int Stop), string> vehicles, int part) => new(
                [
                    .. _leave.Zip(_arrive, (leave, arrive) => new MovementTimes(
                        PlanTime.FromUnits(solver.Value(leave)),
                        PlanTime.FromUnits(solver.Value(arrive)))),
                ],
                [
                    .. Route.Stops.Select((stop, index) => stop switch
                    {
                        _ when index == 0 => Route.Start.Holder,
                        ProcessStop process => MachineAt(solver, process, index).Name,
                        TripStop => vehicles[(part, index)],
                        _ => "",
                    }),
                ]);

        /// <summary>The process before a limit can end when the part leaves the machine, if it can start
        /// later.</summary>
        private Moment ProcessEnd(RouteLimit limit) => limit switch
        {
            { ProcessEnd: TimeSpan end } => new Moment(null, PlanTime.ToUnits(end)),
            { CanStartLater: true } => Leave(limit.From),
            { From: 0 } => new Moment(
                null, PlanTime.ToUnits(Route.Start.ReadyAt + limit.ProcessTime)),
            _ => ArriveEnd(limit.From - 1).After(PlanTime.ToUnits(limit.ProcessTime)),
        };

        private Machine MachineAt(CpSolver solver, ProcessStop process, int stop) =>
            _machines.TryGetValue(stop, out BoolVar[]? choices)
                ? process.Machines[Array.FindIndex(choices, solver.BooleanValue)]
                : process.Machines[0];

        private long DurationOf(int movement) =>
            PlanTime.ToUnits(Route.Movements[movement].Duration);

        /// <summary>Without a wait, one movement takes the part to the next stop. With a wait, there is a
        /// second movement.</summary>
        private void AddMovement(int index, MovementTimes times)
        {
            Movement movement = Route.Movements[index];
            long duration = DurationOf(index);
            _leave[index] = _owner.NewTime(PlanTime.ToUnits(times.Leave));
            _owner.Use(
                movement.Device, _owner.Model.NewFixedSizeIntervalVar(_leave[index], duration, ""));
            if (!movement.CanWait)
            {
                _arrive[index] = _leave[index];
                return;
            }

            _arrive[index] = _owner.NewTime(PlanTime.ToUnits(times.Arrive));
            BoolVar waits = _owner.NewChoice(times.Waits);
            _waits[index] = waits;
            if (movement.MustWait)
            {
                _ = _owner.Model.Add(waits == 1);
            }

            _owner.Model.Add(_arrive[index] == _leave[index]).OnlyEnforceIf(waits.Not());
            _owner.Model.Add(_arrive[index] >= _leave[index] + duration).OnlyEnforceIf(waits);
            _owner.Use(
                movement.Device,
                _owner.Model.NewOptionalFixedSizeIntervalVar(_arrive[index], duration, waits, ""));
        }

        /// <summary>A machine or a transfer place has the part from the movement that brings it until the
        /// end of the movement that takes it away.</summary>
        private void AddStop(int stop, string selected)
        {
            Moment start = Arrive(stop - 1);
            Moment end = LeaveEnd(stop);
            switch (Route.Stops[stop])
            {
                case TransferStop transfer:
                    _owner.Use(transfer.Place, _owner.Between(start, end));
                    break;
                case ProcessStop { Machines: [Machine only] }:
                    _owner.Use(only.Name, _owner.Between(start, end));
                    break;
                case ProcessStop process:
                    BoolVar[] choices =
                    [
                        .. process.Machines.Select(
                            machine => _owner.NewChoice(machine.Name == selected)),
                    ];
                    _machines[stop] = choices;
                    _ = _owner.Model.AddExactlyOne(choices);
                    foreach ((Machine machine, BoolVar choice) in process.Machines.Zip(choices))
                    {
                        _owner.Use(machine.Name, _owner.Between(start, end, choice));
                    }

                    break;
                default:
                    break;
            }
        }
    }

    /// <summary>The sequence of the transports for each vehicle. It is a tour through the transports, as
    /// for a van that delivers parcels.</summary>
    private sealed class VehicleModel
    {
        private readonly ScheduleModel _owner;
        private readonly Trip[] _trips;

        /// <summary>The choice that one transport comes directly after a different one.</summary>
        private readonly Dictionary<(int First, int Next), BoolVar> _next = [];

        /// <summary>The choice that a transport is the first one of a vehicle.</summary>
        private readonly Dictionary<(int Vehicle, int First), BoolVar> _first = [];

        public VehicleModel(ScheduleModel owner, Schedule start)
        {
            _owner = owner;
            _trips = [.. TripsOf(owner, start)];
            if (_trips.Length == 0)
            {
                return;
            }

            int[] before = [.. _trips.Select((trip, index) => Array.FindLastIndex(
                _trips[..index], other => other.Vehicle == trip.Vehicle))];
            MultipleCircuitConstraint tours = _owner.Model.AddMultipleCircuit();
            for (int next = 0; next < _trips.Length; next++)
            {
                VehicleState? called = CalledFor(next);
                AddFirst(tours, next, before[next], called);
                BoolVar isLast = _owner.NewChoice(!before.Contains(next));
                _ = tours.AddArc(next + 1, 0, isLast);
                for (int first = 0; first < _trips.Length && called is null; first++)
                {
                    if (before[next] == first || CanFollow(first, next))
                    {
                        BoolVar follows = _owner.NewChoice(before[next] == first);
                        _next[(first, next)] = follows;
                        _ = tours.AddArc(first + 1, next + 1, follows);
                        Comes(next, _trips[first].End, _trips[first].Way.EndArea, follows);
                    }
                }
            }

            for (int vehicle = 0; vehicle < _owner._problem.Vehicles.Count; vehicle++)
            {
                _ = _owner.Model.AddAtMostOne(
                    _first.Where(entry => entry.Key.Vehicle == vehicle).Select(entry => entry.Value));
            }
        }

        public bool HasAllSequences => _trips.Length <= _transportsForAllSequences;

        /// <summary>Returns the vehicle for each stop of a part that is a transport.</summary>
        public Dictionary<(int Part, int Stop), string> Read(CpSolver solver)
        {
            Dictionary<(int Part, int Stop), string> vehicles = [];
            var next = _next.Where(entry => solver.BooleanValue(entry.Value))
                .ToDictionary(entry => entry.Key.First, entry => entry.Key.Next);
            foreach (((int vehicle, int first), _) in
                _first.Where(entry => solver.BooleanValue(entry.Value)))
            {
                int? trip = first;
                while (trip is int now)
                {
                    vehicles[(_trips[now].Part, _trips[now].Stop)] =
                        _owner._problem.Vehicles[vehicle].Name;
                    trip = next.TryGetValue(now, out int after) ? after : null;
                }
            }

            return vehicles;
        }

        /// <summary>Returns the vehicle that comes for a transport already.</summary>
        private VehicleState? CalledFor(int trip) =>
            _owner._parts[_trips[trip].Part].Route is PartRoute route
            && route.Stops[_trips[trip].Stop] == route.NextTrip
            && Array.FindIndex(_trips, other => other.Part == _trips[trip].Part) == trip
                ? _owner._problem.CalledFor(route.Part.Name)
                : null;

        /// <summary>Returns all transports that did not start, in the sequence of the first schedule.
        /// </summary>
        private static IEnumerable<Trip> TripsOf(ScheduleModel owner, Schedule start) =>
            from entry in owner._parts.Select((part, index) => (part, index))
            from stop in Enumerable.Range(1, entry.part.Route.Stops.Count - 1)
            where entry.part.Route.Stops[stop] is TripStop
            let load = entry.part.Arrive(stop - 1)
            orderby owner.ValueOf(load), entry.index
            select new Trip(
                entry.index,
                stop,
                (TripStop)entry.part.Route.Stops[stop],
                load,
                entry.part.LeaveEnd(stop),
                start.Parts[entry.index].Selected[stop]);

        /// <summary>A vehicle can do its first transport when it is free. When it comes for a part
        /// already, this is its first transport.</summary>
        private void AddFirst(
            MultipleCircuitConstraint tours, int trip, int before, VehicleState? called)
        {
            IReadOnlyList<VehicleState> vehicles = _owner._problem.Vehicles;
            BoolVar isFirst = _owner.NewChoice(before < 0);
            _ = tours.AddArc(0, trip + 1, isFirst);
            List<ILiteral> choices = [isFirst.Not()];
            for (int vehicle = 0; vehicle < vehicles.Count; vehicle++)
            {
                VehicleState state = vehicles[vehicle];
                // One that comes for this part is already on its way to the start.
                string area = called is null ? state.NextArea : state.Area;
                bool isPossible = called is null
                    ? state.Work is not { Task: VehicleTask.Load }
                        && _owner._problem.EmptyTrip(area, _trips[trip].Way.StartArea) is not null
                    : called == state;
                if (!isPossible)
                {
                    continue;
                }

                BoolVar choice = _owner.NewChoice(
                    before < 0 && _trips[trip].Vehicle == state.Name);
                _first[(vehicle, trip)] = choice;
                choices.Add(choice);
                Comes(trip, FreeMomentOf(state), area, choice);
            }

            _ = _owner.Model.AddExactlyOne(choices);
        }

        /// <summary>A vehicle with a part is free when an arm took this part away.</summary>
        private Moment FreeMomentOf(VehicleState vehicle) =>
            vehicle.Work is { Task: VehicleTask.Drive or VehicleTask.Unload } work
                ? _owner._parts.Single(part => part.Route.Part.Name == work.Part).LeaveEnd(0)
                : new Moment(null, PlanTime.ToUnits(vehicle.FreeAt));

        /// <summary>Two transports of a part have a fixed sequence.</summary>
        private bool CanFollow(int first, int next) => first != next
            && (_trips[first].Part != _trips[next].Part || _trips[first].Stop < _trips[next].Stop)
            && _owner._problem.EmptyTrip(
                _trips[first].Way.EndArea, _trips[next].Way.StartArea) is not null
            && (HasAllSequences || Math.Abs(first - next) <= _nearTransports);

        /// <summary>The vehicle must drive to the part before an arm can load it. It cannot come before
        /// the end of an earlier transport of the same part.</summary>
        private void Comes(int trip, Moment free, string area, BoolVar when)
        {
            long empty = PlanTime.ToUnits(
                _owner._problem.EmptyTrip(area, _trips[trip].Way.StartArea) ?? TimeSpan.Zero);
            _owner.Model.Add(_trips[trip].Load.ToExpression() >= free.After(empty).ToExpression())
                .OnlyEnforceIf(when);
            if (empty > 0 && EndBefore(_trips[trip]) is Moment end)
            {
                _owner.Model.Add(_trips[trip].Load.ToExpression() >= end.After(empty).ToExpression())
                    .OnlyEnforceIf(when);
            }
        }

        /// <summary>Returns the end of the transport of the same part before this one, or null when this
        /// is its first one.</summary>
        private Moment? EndBefore(Trip trip)
        {
            Trip? samePart = _trips.LastOrDefault(
                other => other.Part == trip.Part && other.Stop < trip.Stop);
            PartVariables part = _owner._parts[trip.Part];
            if (samePart is not null)
            {
                return samePart.End;
            }

            // The plan can also start while the part is on a vehicle, or while a vehicle that the part
            // does not need any more comes for it.
            VehicleState? leaves = _owner._problem.Vehicles.FirstOrDefault(
                vehicle => vehicle.Work is { Task: VehicleTask.Leave } work
                    && work.Part == part.Route.Part.Name);
            return part.Route.Stops[0] is TripStop
                ? part.LeaveEnd(0)
                : leaves is null ? null : new Moment(null, PlanTime.ToUnits(leaves.FreeAt));
        }

        /// <summary>One transport of a part.</summary>
        /// <param name="Part">The number of the part.</param>
        /// <param name="Stop">The number of the stop in its route.</param>
        /// <param name="Way">The areas.</param>
        /// <param name="Load">The start of the movement that puts the part on the vehicle.</param>
        /// <param name="End">The end of the movement that takes it away.</param>
        /// <param name="Vehicle">The vehicle in the first schedule.</param>
        private sealed record Trip(
            int Part, int Stop, TripStop Way, Moment Load, Moment End, string Vehicle);
    }
}
