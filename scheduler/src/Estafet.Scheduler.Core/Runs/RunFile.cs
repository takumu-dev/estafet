using System.Text.Json;

namespace Estafet.Scheduler.Runs;

/// <summary>The data of one run that the scheduler needs. See api/run-file/run.schema.json.</summary>
internal sealed record RunFile(
    string Run,
    string Version,
    int Seed,
    string FactoryFile,
    string ScenarioFile,
    string Factory,
    string Scenario,
    TimeSpan PlannedArmMove,
    IReadOnlyList<Arm> Arms,
    IReadOnlyList<Machine> Machines,
    IReadOnlyList<Place> Places,
    IReadOnlyList<ProcessProgram> Programs,
    IReadOnlyList<Part> Parts,
    Fleet? Fleet = null)
{
    public IEnumerable<Device> Devices =>
        [.. Arms, .. Machines, .. Fleet is null ? Array.Empty<Device>() : [Fleet.Manager]];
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

/// <summary>A place for one part.</summary>
internal sealed record Place(string Name, string Area, PlaceType Type);

internal enum PlaceType
{
    Waiting,
    Machine,

    /// <summary>The tray of the vehicle that stands at a dock.</summary>
    Dock,
}

/// <summary>A process program of a machine type.</summary>
internal sealed record ProcessProgram(string MachineType, int Number, TimeSpan Duration);

/// <summary>A part, and its way through the factory.</summary>
internal sealed record Part(
    string Name,
    string Type,
    string Start,
    IReadOnlyList<RouteStep> Steps,
    PlaceType EndType);

/// <summary>One process of a part.</summary>
internal sealed record RouteStep(string MachineType, int Program);

/// <summary>The program that moves parts between the areas, and its vehicles.</summary>
internal sealed record Fleet(
    FleetManager Manager,
    IReadOnlyList<Vehicle> Vehicles,
    IReadOnlyList<PlannedTransport> PlannedTransports);

/// <summary>The device that selects the vehicles.</summary>
internal sealed record FleetManager(
    string Name, string Plugin, string Vendor, string Model, string Address, JsonElement Settings)
    : Device(Name, Plugin, Vendor, Model, Address, Settings);

/// <summary>A vehicle. Only the fleet manager speaks to it. At the start, it is at a dock.</summary>
internal sealed record Vehicle(string Name, string Vendor, string Model, string Start);

/// <summary>The planned time of a trip from one area to a different one.</summary>
internal sealed record PlannedTransport(string StartArea, string EndArea, TimeSpan Duration);
