using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Planning;

/// <summary>What a planner must find times for: the way of each part, without any time.</summary>
/// <param name="Run">The factory and the scenario.</param>
/// <param name="State">Where all parts and vehicles are at the start of the plan.</param>
/// <param name="Routes">The remaining ways of all parts.</param>
internal sealed record PlanningProblem(
    RunFile Run, FactoryState State, IReadOnlyList<PartRoute> Routes)
{
    /// <summary>How many parts can be in each area. An area without waiting places has no limit,
    /// because a part goes directly from device to device there.</summary>
    public IReadOnlyDictionary<string, int> AreaLimits { get; } = Run.Places
        .Where(place => place.Type is PlaceType.Waiting)
        .GroupBy(place => place.Area)
        .ToDictionary(area => area.Key, area => area.Count());

    /// <summary>The groups of places where parts end, with the places of each group.</summary>
    public IReadOnlyDictionary<PlaceGroup, IReadOnlyList<Place>> EndPlaces { get; } = Routes
        .Select(route => (route.Stops[^1] as EndStop)?.Places)
        .OfType<PlaceGroup>()
        .Distinct()
        .ToDictionary(group => group, group => PlacesOf(Run, group));

    /// <summary>The vehicles. One that comes for a part which does not need it any more is empty, and it
    /// must only leave.</summary>
    public IReadOnlyList<VehicleState> Vehicles { get; } =
    [
        .. State.Vehicles.Select(vehicle =>
            vehicle.Work is { Task: VehicleTask.Load } work
            && Routes.Single(route => route.Part.Name == work.Part).NextTrip is var trip
            && (trip?.StartArea, trip?.EndArea) != (work.StartArea, work.EndArea)
                ? vehicle with
                {
                    // The steps of a part go one after the other, and the vehicle leaves in one of them.
                    FreeAt = PlanTime.Latest(vehicle.FreeAt, State.ReadyAt(work.Part)),
                    Work = work with { Task = VehicleTask.Leave },
                }
                : vehicle),
    ];

    /// <summary>Returns the vehicle that comes for a part, or null when the plan must call one.</summary>
    public VehicleState? CalledFor(string part) => Vehicles.FirstOrDefault(
        vehicle => vehicle.Work is { Task: VehicleTask.Load } work && work.Part == part);

    /// <summary>Returns the group to which a place belongs, when parts end there.</summary>
    public PlaceGroup? EndGroupOf(Place place) => EndPlaces
        .Where(group => group.Value.Contains(place))
        .Select(group => group.Key)
        .FirstOrDefault();

    /// <summary>The time of an empty vehicle from one area to the next one, or null when the run does not
    /// have this way.</summary>
    public TimeSpan? EmptyTrip(string startArea, string endArea) => startArea == endArea
        ? TimeSpan.Zero
        : Run.Fleet?.TripTime(startArea, endArea) is TimeSpan time
            ? PlanTime.RoundUp(time)
            : null;

    private static IReadOnlyList<Place> PlacesOf(RunFile run, PlaceGroup group)
    {
        var cells = run.StorageRobots
            .FirstOrDefault(robot => robot.Name == group.Robot)
            ?.Cells.Select(cell => cell.Place).ToHashSet();
        return
        [
            .. run.Places.Where(place => place.Area == group.Area
                && place.Type == group.Type
                && (cells is null || cells.Contains(place.Name))),
        ];
    }
}

/// <summary>
/// The way of a part: it is at a stop, a movement takes it to the next one, and so on. There is one
/// movement between two stops.
/// </summary>
/// <param name="Part">The part.</param>
/// <param name="Start">How the part starts at its first stop.</param>
/// <param name="Stops">The stops. A part that the plan does not move has only one.</param>
/// <param name="Movements">The movement with number i starts at the stop with number i.</param>
/// <param name="Stays">When the part needs a waiting place.</param>
/// <param name="Limits">The time limits between two of its processes.</param>
internal sealed record PartRoute(
    Part Part,
    RouteStart Start,
    IReadOnlyList<Stop> Stops,
    IReadOnlyList<Movement> Movements,
    IReadOnlyList<Stay> Stays,
    IReadOnlyList<RouteLimit> Limits)
{
    /// <summary>The first transport that did not start, or null when the part needs no vehicle.</summary>
    public TripStop? NextTrip => Stops.Skip(1).OfType<TripStop>().FirstOrDefault();

    /// <summary>The numbers of the stops where a machine gets the part.</summary>
    public IEnumerable<int> ProcessStops =>
        Enumerable.Range(1, Stops.Count - 1).Where(stop => Stops[stop] is ProcessStop);

    /// <summary>The earliest time when the part can leave its first stop.</summary>
    public TimeSpan FirstLeave => Start.ReadyAt + Stops[0].Duration;

    /// <summary>Returns the time when the part is at a stop: the end of the movement to it.</summary>
    public TimeSpan ArrivalAt(int stop, ScheduledPart times) => stop == 0
        ? Start.ReadyAt
        : times.Movements[stop - 1].Arrive + Movements[stop - 1].Duration;
}

/// <summary>How a part starts at its first stop.</summary>
/// <param name="ReadyAt">When the first stop can start to work with the part. The part can still be on its
/// way to the stop, or in a process, when the plan starts.</param>
/// <param name="Holder">The name of the machine, the vehicle or the transfer place that has the part. It
/// is empty for all other places.</param>
/// <param name="IsInProcess">The part already left the place where it was at the start of the run.</param>
internal sealed record RouteStart(TimeSpan ReadyAt, string Holder, bool IsInProcess);

/// <summary>Something that holds a part between two movements.</summary>
/// <param name="Duration">The shortest time between the two movements.</param>
internal abstract record Stop(TimeSpan Duration);

/// <summary>A place where the part is at the start of the plan, and which is only for it.</summary>
internal sealed record StartStop(Place Place) : Stop(TimeSpan.Zero);

/// <summary>A place where an arm and a storage robot pass the part to each other.</summary>
internal sealed record TransferStop(string Place) : Stop(TimeSpan.Zero);

/// <summary>One machine does one or more programs, one directly after the other.</summary>
/// <param name="MachineType">The type of the machine.</param>
/// <param name="Machines">The machines that accept the part. The planner selects one.</param>
/// <param name="Programs">The programs, in their sequence.</param>
/// <param name="Duration">The time of all programs that did not start before the plan.</param>
internal sealed record ProcessStop(
    string MachineType,
    IReadOnlyList<Machine> Machines,
    IReadOnlyList<ProcessProgram> Programs,
    TimeSpan Duration)
    : Stop(Duration);

/// <summary>A vehicle takes the part to a different area. The time is zero when it already drives.
/// </summary>
internal sealed record TripStop(string StartArea, string EndArea, TimeSpan Duration) : Stop(Duration);

/// <summary>One of the places where the part can end. They are all equal for the times.</summary>
internal sealed record EndStop(PlaceGroup Places) : Stop(TimeSpan.Zero);

/// <summary>All places of one type in one area. In a rack, only one robot reaches them.</summary>
internal sealed record PlaceGroup(string Area, PlaceType Type, string? Robot);

/// <summary>An arm or a storage robot takes the part from one stop to the next one.</summary>
/// <param name="Area">The area of the device.</param>
/// <param name="Device">The arm or the storage robot.</param>
/// <param name="Duration">The time of one movement.</param>
/// <param name="CanWait">The arm can also put the part into a waiting place and take it to the next
/// stop later. This needs two movements.</param>
/// <param name="MustWait">The part goes from one vehicle to the next one. It must wait between them,
/// because a part has only one vehicle at a time.</param>
internal sealed record Movement(
    string Area, string Device, TimeSpan Duration, bool CanWait, bool MustWait = false);

/// <summary>
/// The time when one waiting place is only for this part. A part in a machine keeps its place, so an
/// arm can always empty a machine.
/// </summary>
/// <param name="Area">The area.</param>
/// <param name="First">The movement into the area, or null when the part is there at the start.</param>
/// <param name="Last">The movement out of the area, or null when the part ends there.</param>
internal sealed record Stay(string Area, int? First, int? Last)
{
    /// <summary>One movement can take the part through the area. The part then needs a place only when
    /// it waits.</summary>
    public bool OnlyWhenWaiting => First is not null && First == Last;
}

/// <summary>A time limit between two processes of a part.</summary>
/// <param name="From">The number of the stop where the time starts, at its end.</param>
/// <param name="To">The number of the stop where the time ends, at its start.</param>
/// <param name="Limit">The limit.</param>
/// <param name="CanStartLater">The last program before the limit can start later than possible, while the
/// part is in the machine. This is not permitted when it is also the first program after a different
/// limit, because the part would then wait longer for that one.</param>
/// <param name="ProcessTime">The time of all programs before the limit. It is not rounded up as at the
/// stop, so that the part does not wait longer than the planner thinks.</param>
/// <param name="ProcessEnd">The end of the last program before the limit when it started before the plan.
/// The time can be in the past. Without a value, the plan has this program.</param>
internal sealed record RouteLimit(
    int From,
    int To,
    TimeLimit Limit,
    bool CanStartLater,
    TimeSpan ProcessTime,
    TimeSpan? ProcessEnd = null);
