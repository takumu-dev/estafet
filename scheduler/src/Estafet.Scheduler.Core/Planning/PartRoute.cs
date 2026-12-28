using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Planning;

/// <summary>What a planner must find times for: the way of each part, without any time.</summary>
/// <param name="Run">The factory and the scenario.</param>
/// <param name="Routes">The ways of the parts that are in the plan.</param>
internal sealed record PlanningProblem(RunFile Run, IReadOnlyList<PartRoute> Routes)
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

    public IReadOnlyList<Vehicle> Vehicles => Run.Fleet?.Vehicles ?? [];

    /// <summary>Returns the group to which a place belongs, when parts end there.</summary>
    public PlaceGroup? EndGroupOf(Place place) => EndPlaces
        .Where(group => group.Value.Contains(place))
        .Select(group => group.Key)
        .FirstOrDefault();

    /// <summary>The area where a vehicle is at the start of the plan.</summary>
    public string AreaOf(Vehicle vehicle) =>
        Run.Places.Single(place => place.Name == vehicle.Start).Area;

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
/// <param name="Stops">The stops. A part that is at its end from the start has only one.</param>
/// <param name="Movements">The movement with number i starts at the stop with number i.</param>
/// <param name="Stays">When the part needs a waiting place.</param>
/// <param name="Limits">The time limits between two of its processes.</param>
internal sealed record PartRoute(
    Part Part,
    IReadOnlyList<Stop> Stops,
    IReadOnlyList<Movement> Movements,
    IReadOnlyList<Stay> Stays,
    IReadOnlyList<RouteLimit> Limits)
{
    /// <summary>Returns the time when the part is at a stop: the end of the movement to it.</summary>
    public TimeSpan ArrivalAt(int stop, ScheduledPart times) =>
        times.Movements[stop - 1].Arrive + Movements[stop - 1].Duration;
}

/// <summary>Something that holds a part between two movements.</summary>
/// <param name="Duration">The shortest time between the two movements.</param>
internal abstract record Stop(TimeSpan Duration);

/// <summary>The place where the part is at the start of the plan.</summary>
internal sealed record StartStop(Place Place) : Stop(TimeSpan.Zero);

/// <summary>A place where an arm and a storage robot pass the part to each other.</summary>
internal sealed record TransferStop(string Place) : Stop(TimeSpan.Zero);

/// <summary>One machine does one or more programs, one directly after the other.</summary>
/// <param name="MachineType">The type of the machine.</param>
/// <param name="Machines">The machines that accept the part. The planner selects one.</param>
/// <param name="Programs">The programs, in their sequence.</param>
/// <param name="Duration">The time of all programs.</param>
internal sealed record ProcessStop(
    string MachineType,
    IReadOnlyList<Machine> Machines,
    IReadOnlyList<ProcessProgram> Programs,
    TimeSpan Duration)
    : Stop(Duration);

/// <summary>A vehicle takes the part to a different area.</summary>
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
internal sealed record Movement(string Area, string Device, TimeSpan Duration, bool CanWait);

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
internal sealed record RouteLimit(
    int From, int To, TimeLimit Limit, bool CanStartLater, TimeSpan ProcessTime);
