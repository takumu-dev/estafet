using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Planning;

/// <summary>
/// Puts the changes of a run into the earlier plan. A part that was in the plan keeps its times. A
/// rejected part leaves its machine or its area when the plan takes it out of there, and goes to the
/// reject place. A new part comes after all others, and the search then finds a better time for it.
/// </summary>
internal sealed class EarlierPlan
{
    private readonly PlanningProblem _problem;
    private readonly ILookup<string, PlannedStep> _steps;

    /// <summary>The end of all steps before the next one that this class adds.</summary>
    private TimeSpan _end;

    /// <summary>The area where the vehicle for these steps is.</summary>
    private string _area;
    private readonly VehicleState? _vehicle;

    private EarlierPlan(PlanningProblem problem, IReadOnlyList<PlannedStep> steps)
    {
        _problem = problem;
        _steps = steps.ToLookup(step => step.Part);
        _end = steps.Select(step => step.End)
            .Concat(problem.Routes.Select(route => route.FirstLeave))
            .Concat(problem.Vehicles.Select(vehicle => vehicle.FreeAt))
            .Max();
        _vehicle = problem.Vehicles.Count > 0 ? problem.Vehicles[0] : null;
        _area = steps.OfType<TransportStep>().LastOrDefault(step => step.Vehicle == _vehicle?.Name)?.EndArea
            ?? _vehicle?.NextArea ?? "";
    }

    /// <summary>Returns the start of the new plan, and the times that a step must keep if possible.
    /// </summary>
    /// <param name="problem">The remaining ways of the parts.</param>
    /// <param name="steps">The remaining steps of the earlier plan, with the times that they get in the
    /// present state of the factory.</param>
    public static (Schedule Start, IReadOnlyList<ScheduledPart?> Earlier) Change(
        PlanningProblem problem, IReadOnlyList<PlannedStep> steps)
    {
        EarlierPlan plan = new(problem, steps);
        var phases = problem.State.Parts.ToDictionary(part => part.Part.Name, part => part.Phase);
        ScheduledPart?[] kept =
            [.. problem.Routes.Select(route => plan.Keep(route, phases[route.Part.Name]))];
        ScheduledPart[] all =
            [.. problem.Routes.Zip(kept, (route, times) => times ?? plan.AddAtEnd(route))];
        return (
            new Schedule(all),
            [
                .. problem.Routes.Zip(kept, (route, times) =>
                    phases[route.Part.Name] is PartPhase.InProcess ? times : null),
            ]);
    }

    /// <summary>Returns the times of a part from the earlier plan, or null when the plan does not have its
    /// way.</summary>
    private ScheduledPart? Keep(PartRoute route, PartPhase phase)
    {
        CarryStep[] carries = [.. _steps[route.Part.Name].OfType<CarryStep>()];
        return phase is PartPhase.Rejected
            ? KeepRejected(route, carries)
            : KeepInProcess(route, carries);
    }

    private ScheduledPart? KeepInProcess(PartRoute route, CarryStep[] carries)
    {
        List<MovementTimes> movements = [];
        int next = 0;
        for (int index = 0; index < route.Movements.Count; index++)
        {
            if (next >= carries.Length || carries[next].Device != route.Movements[index].Device)
            {
                return null;
            }

            CarryStep leave = carries[next++];
            bool waits = next < carries.Length
                && carries[next].Device == leave.Device
                && carries[next].From is string place
                && place == leave.To
                && TypeOf(place) is PlaceType.Waiting;
            movements.Add(new MovementTimes(leave.Start, waits ? carries[next++].Start : leave.Start));
        }

        return next < carries.Length
            ? null
            : new ScheduledPart(movements, SelectedFor(route, carries));
    }

    /// <summary>A rejected part does not go to its machines. It leaves its place when the earlier plan
    /// takes it out of there, and waits until the earlier plan brings it to the next vehicle.</summary>
    private ScheduledPart? KeepRejected(PartRoute route, CarryStep[] carries)
    {
        List<MovementTimes> movements = [];
        int next = 0;
        for (int index = 0; index < route.Movements.Count; index++)
        {
            Movement movement = route.Movements[index];
            bool fromVehicle = route.Stops[index] is TripStop;
            bool toVehicle = route.Stops[index + 1] is TripStop;
            int leave = Array.FindIndex(carries, next, carry => carry.From is null == fromVehicle);
            int bring = leave < 0
                ? leave
                : Array.FindIndex(carries, leave, carry => !toVehicle || carry.To is null);
            if (bring < 0
                || carries[leave].Device != movement.Device
                || carries[bring].Device != movement.Device)
            {
                return null;
            }

            movements.Add(new MovementTimes(
                carries[movement.CanWait ? leave : bring].Start, carries[bring].Start));
            next = bring + 1;
        }

        return new ScheduledPart(movements, SelectedFor(route, carries));
    }

    private string[] SelectedFor(PartRoute route, CarryStep[] carries)
    {
        string[] machines =
        [
            .. carries.Select(carry => carry.To).OfType<string>()
                .Where(place => TypeOf(place) is PlaceType.Machine),
        ];
        // Each transport has one last task.
        string[] vehicles =
        [
            .. _steps[route.Part.Name].OfType<TransportStep>()
                .Where(step => step.Task is TransportTask.ReleaseVehicle)
                .Select(step => step.Vehicle),
        ];
        // The first task can belong to a transport whose part is not on the vehicle any more.
        int trips = route.Stops.Count(stop => stop is TripStop);
        int trip = Math.Max(0, vehicles.Length - trips);
        int machine = 0;
        return
        [
            .. route.Stops.Select((stop, index) => stop switch
            {
                TripStop when trip < vehicles.Length => vehicles[trip++],
                ProcessStop when index > 0 && machine < machines.Length => machines[machine++],
                _ when index == 0 => route.Start.Holder,
                _ => "",
            }),
        ];
    }

    private PlaceType TypeOf(string name) =>
        _problem.Run.Places.Single(place => place.Name == name).Type;

    /// <summary>Moves a part when all other parts are at their ends.</summary>
    private ScheduledPart AddAtEnd(PartRoute route)
    {
        List<MovementTimes> movements = [];
        List<string> selected = [route.Start.Holder];
        for (int index = 0; index < route.Movements.Count; index++)
        {
            (Stop stop, Movement movement) = (route.Stops[index + 1], route.Movements[index]);
            TimeSpan leave = _end;
            _end += movement.MustWait ? movement.Duration : TimeSpan.Zero;
            VehicleState? called = _problem.CalledFor(route.Part.Name);
            if (stop is TripStop trip)
            {
                VehicleState? vehicle = trip == route.NextTrip && called is not null ? called : _vehicle;
                if (vehicle != called)
                {
                    _end += _problem.EmptyTrip(_area, trip.StartArea) ?? TimeSpan.Zero;
                }

                _area = vehicle == _vehicle ? trip.EndArea : _area;
                selected.Add(vehicle?.Name ?? "");
            }
            else
            {
                selected.Add(stop is ProcessStop process ? process.Machines[0].Name : "");
            }

            movements.Add(new MovementTimes(movement.MustWait ? leave : _end, _end));
            _end += movement.Duration + stop.Duration;
        }

        return new ScheduledPart(movements, selected);
    }
}
