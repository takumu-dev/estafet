using System.Text.Json;

namespace Estafet.Scheduler.Runs;

/// <summary>The data of one run that the scheduler needs. See api/run-file/run.schema.json.</summary>
internal sealed record RunFile(
    string Run,
    string Version,
    int Seed,
    string FactoryFile,
    string ProductsFile,
    string ScenarioFile,
    string Factory,
    string Scenario,
    TimeSpan PlannedArmMove,
    TimeSpan LongestDelay,
    IReadOnlyList<Arm> Arms,
    IReadOnlyList<Machine> Machines,
    IReadOnlyList<StorageRobot> StorageRobots,
    IReadOnlyList<Place> Places,
    IReadOnlyList<ProcessProgram> Programs,
    IReadOnlyList<TimeLimit> TimeLimits,
    IReadOnlyList<Part> Parts,
    Fleet? Fleet = null)
{
    public IEnumerable<Device> Devices =>
    [
        .. Arms,
        .. Machines,
        .. StorageRobots,
        .. Fleet is null ? Array.Empty<Device>() : [Fleet.Manager],
    ];
}

/// <summary>What all devices have. Only the plugin reads the address and the settings.</summary>
internal abstract record Device(
    string Name, string Plugin, string Vendor, string Model, string Address, JsonElement Settings);

/// <summary>An arm. It reaches all places in its area, and it can take only parts of the accepted
/// types.</summary>
internal sealed record Arm(
    string Name,
    string Area,
    string Plugin,
    string Vendor,
    string Model,
    string Address,
    JsonElement Settings,
    IReadOnlyList<string> AcceptedTypes)
    : Device(Name, Plugin, Vendor, Model, Address, Settings);

/// <summary>A machine. Its place for a part has the same name. The type is a name that the routes
/// use, so a new type needs no change here. The machine can do only parts of the accepted types.
/// </summary>
internal sealed record Machine(
    string Name,
    string Area,
    string Type,
    string Plugin,
    string Vendor,
    string Model,
    string Address,
    JsonElement Settings,
    IReadOnlyList<string> AcceptedTypes)
    : Device(Name, Plugin, Vendor, Model, Address, Settings);

/// <summary>A robot that is attached to a rack. It moves parts of the accepted types between the
/// cells and two transfer places: one for incoming parts, and one for outgoing parts.</summary>
internal sealed record StorageRobot(
    string Name,
    string Area,
    string Plugin,
    string Vendor,
    string Model,
    string Address,
    JsonElement Settings,
    IReadOnlyList<string> AcceptedTypes,
    string Incoming,
    string Outgoing,
    IReadOnlyList<Cell> Cells,
    TimeSpan PlannedMove)
    : Device(Name, Plugin, Vendor, Model, Address, Settings);

/// <summary>A cell of a rack. The place with this name has its position.</summary>
internal sealed record Cell(string Place, int Row, int Column);

/// <summary>A place for one part. The position is in metres.</summary>
internal sealed record Place(string Name, string Area, PlaceType Type, double X, double Y, double Z);

internal enum PlaceType
{
    Waiting,

    /// <summary>A place where parts come into the factory and leave it.</summary>
    Bay,
    Machine,

    /// <summary>The tray of the vehicle that stands at a dock.</summary>
    Dock,

    /// <summary>A cell of a rack. Only the storage robot can reach it.</summary>
    Storage,

    /// <summary>A place where an arm and a storage robot pass a part to each other.</summary>
    Transfer,

    /// <summary>A place for one rejected part. The part stays there until the end of the run.</summary>
    Reject,
}

/// <summary>A process program of a machine type.</summary>
internal sealed record ProcessProgram(string MachineType, int Number, TimeSpan Duration);

/// <summary>How long a part can wait between two processes, one directly after the other. The time starts
/// at the end of the first process. It ends at the start of the second one.</summary>
/// <param name="After">The type of the first machine.</param>
/// <param name="Before">The type of the second machine.</param>
/// <param name="Planned">The planner keeps this time when it is possible.</param>
/// <param name="Maximum">After this time, the part is rejected.</param>
internal sealed record TimeLimit(string After, string Before, TimeSpan Planned, TimeSpan Maximum);

/// <summary>A part, and its way through the factory.</summary>
/// <param name="Name">The name of the part.</param>
/// <param name="Type">The type of the part.</param>
/// <param name="Start">The place where the part is at the start of the run.</param>
/// <param name="Steps">Its processes.</param>
/// <param name="EndType">The type of the place where the part must go after them.</param>
/// <param name="Arrival">When the part arrives, as a time since the start of the first plan. Before this
/// time, the scheduler does nothing with it. Without a value, the part is in the first plan.</param>
/// <param name="IsSpare">The part is in no plan before a person releases it. It has no arrival.</param>
internal sealed record Part(
    string Name,
    string Type,
    string Start,
    IReadOnlyList<RouteStep> Steps,
    PlaceType EndType,
    TimeSpan? Arrival = null,
    bool IsSpare = false);

/// <summary>One process of a part.</summary>
internal sealed record RouteStep(string MachineType, int Program);

/// <summary>The program that moves parts between the areas, and its vehicles.</summary>
internal sealed record Fleet(
    FleetManager Manager,
    IReadOnlyList<Vehicle> Vehicles,
    IReadOnlyList<PlannedTransport> PlannedTransports)
{
    /// <summary>Returns the planned time from one area to a different one, or null when there is no way.
    /// </summary>
    public TimeSpan? TripTime(string startArea, string endArea) => PlannedTransports.FirstOrDefault(
        trip => trip.StartArea == startArea && trip.EndArea == endArea)?.Duration;
}

/// <summary>The device that selects the vehicles.</summary>
internal sealed record FleetManager(
    string Name, string Plugin, string Vendor, string Model, string Address, JsonElement Settings)
    : Device(Name, Plugin, Vendor, Model, Address, Settings);

/// <summary>A vehicle. Only the fleet manager speaks to it. At the start, it is at a dock.</summary>
internal sealed record Vehicle(string Name, string Vendor, string Model, string Start);

/// <summary>The planned time of a trip from one area to a different one.</summary>
internal sealed record PlannedTransport(string StartArea, string EndArea, TimeSpan Duration);
