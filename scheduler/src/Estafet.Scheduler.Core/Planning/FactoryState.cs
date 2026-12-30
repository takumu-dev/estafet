using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Planning;

/// <summary>
/// Where all parts and vehicles are when a plan starts. All times are relative to the start of the plan,
/// so a time in the past is negative. A step that a device does now is already complete here, and the
/// times say when it ends.
/// </summary>
/// <param name="Parts">All parts of the run, in the sequence of the run.</param>
/// <param name="Vehicles">All vehicles of the run.</param>
/// <param name="FreeAt">When the devices and the places that a movement uses now are free again.</param>
internal sealed record FactoryState(
    IReadOnlyList<PartState> Parts,
    IReadOnlyList<VehicleState> Vehicles,
    IReadOnlyDictionary<string, TimeSpan> FreeAt)
{
    /// <summary>Returns the state before the first step of a run. The spare parts and the parts that arrive
    /// later stand at their places, but no plan has them yet.</summary>
    public static FactoryState AtStart(RunFile run) => new(
        [
            .. run.Parts.Select(part => new PartState(
                part,
                part.Arrival is null && !part.IsSpare ? PartPhase.InProcess : PartPhase.NotArrived,
                part.Start,
                TimeSpan.Zero)),
        ],
        [
            .. (run.Fleet?.Vehicles ?? []).Select(vehicle => new VehicleState(
                vehicle.Name,
                run.Places.Single(place => place.Name == vehicle.Start).Area,
                TimeSpan.Zero)),
        ],
        new Dictionary<string, TimeSpan>());

    /// <summary>Returns the state in the time units of the planner. Nothing is ready before its real time,
    /// and nothing starts in the past.</summary>
    public FactoryState InPlanTime()
    {
        return new(
            [.. Parts.Select(part => part with { ReadyAt = FromNow(part.ReadyAt) })],
            [.. Vehicles.Select(vehicle => vehicle with { FreeAt = FromNow(vehicle.FreeAt) })],
            FreeAt.ToDictionary(entry => entry.Key, entry => FromNow(entry.Value)));

        static TimeSpan FromNow(TimeSpan time) =>
            time < TimeSpan.Zero ? TimeSpan.Zero : PlanTime.RoundUp(time);
    }

    /// <summary>Returns when a part can do its next step.</summary>
    public TimeSpan ReadyAt(string part) => Parts.Single(state => state.Part.Name == part).ReadyAt;

    /// <summary>Returns the vehicle that has a part or comes for it.</summary>
    public VehicleState? VehicleFor(string part) => Vehicles.FirstOrDefault(
        vehicle => vehicle.Work is { Task: not VehicleTask.Leave } work && work.Part == part);
}

/// <summary>What a plan must do with a part.</summary>
internal enum PartPhase
{
    /// <summary>The part stands at its start place, and the plan does nothing with it.</summary>
    NotArrived,

    /// <summary>The part must do the remaining steps of its route.</summary>
    InProcess,

    /// <summary>The part does no more processes, and it must go to a reject place.</summary>
    Rejected,
}

/// <summary>Where a part is.</summary>
/// <param name="Part">The part.</param>
/// <param name="Phase">What the plan must do with it.</param>
/// <param name="Place">The place or the machine with the part, or null when a vehicle has it.</param>
/// <param name="ReadyAt">When the part can do its next step.</param>
/// <param name="StepsDone">How many steps of its route it did, with the one that it does now.</param>
/// <param name="LastProcess">The last one of these steps, or null when there is none.</param>
internal sealed record PartState(
    Part Part,
    PartPhase Phase,
    string? Place,
    TimeSpan ReadyAt,
    int StepsDone = 0,
    DoneProcess? LastProcess = null)
{
    /// <summary>The processes that the plan must have.</summary>
    public IEnumerable<RouteStep> RemainingSteps =>
        Phase is PartPhase.InProcess ? Part.Steps.Skip(StepsDone) : [];

    /// <summary>The type of the place where the part must end.</summary>
    public PlaceType EndType => Phase is PartPhase.Rejected ? PlaceType.Reject : Part.EndType;
}

/// <summary>A process that started before the plan.</summary>
internal sealed record DoneProcess(string Machine, TimeSpan End);

/// <summary>Where a vehicle is.</summary>
/// <param name="Name">The name of the vehicle.</param>
/// <param name="Area">The area where it is, or where it goes now.</param>
/// <param name="FreeAt">When it can do its next task.</param>
/// <param name="Work">The transport that it does, or null when it is free.</param>
internal sealed record VehicleState(
    string Name, string Area, TimeSpan FreeAt, VehicleWork? Work = null)
{
    /// <summary>The area at the end of its transport, or where it is without one.</summary>
    public string NextArea => Work is { Task: not VehicleTask.Leave } work ? work.EndArea : Area;
}

/// <summary>A transport that started before the plan.</summary>
/// <param name="Part">The part.</param>
/// <param name="StartArea">The area where the part was.</param>
/// <param name="EndArea">The area where the part must go.</param>
/// <param name="Task">What the vehicle does next.</param>
internal sealed record VehicleWork(string Part, string StartArea, string EndArea, VehicleTask Task);

/// <summary>The next task of a vehicle in a transport.</summary>
internal enum VehicleTask
{
    /// <summary>An arm must put the part onto the vehicle.</summary>
    Load,

    /// <summary>The vehicle has the part, and it must drive to the end.</summary>
    Drive,

    /// <summary>The vehicle is with the part at the end, or drives to it.</summary>
    Unload,

    /// <summary>The vehicle is empty, but the fleet manager does not know it yet.</summary>
    Leave,
}
