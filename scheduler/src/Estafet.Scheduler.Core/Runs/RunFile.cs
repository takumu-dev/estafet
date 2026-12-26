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
    IReadOnlyList<Part> Parts)
{
    public IEnumerable<Device> Devices => [.. Arms, .. Machines];
}

/// <summary>What all devices have. Only the plugin reads the address and the settings. The device can
/// do only parts of the accepted types.</summary>
internal abstract record Device(
    string Name,
    string Area,
    string Plugin,
    string Vendor,
    string Model,
    string Address,
    JsonElement Settings,
    IReadOnlyList<string> AcceptedTypes);

/// <summary>An arm. It reaches all places in its area.</summary>
internal sealed record Arm(
    string Name,
    string Area,
    string Plugin,
    string Vendor,
    string Model,
    string Address,
    JsonElement Settings,
    IReadOnlyList<string> AcceptedTypes)
    : Device(Name, Area, Plugin, Vendor, Model, Address, Settings, AcceptedTypes);

/// <summary>A machine. Its place for a part has the same name. The type is a name that the routes
/// use, so a new type needs no change here.</summary>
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
    : Device(Name, Area, Plugin, Vendor, Model, Address, Settings, AcceptedTypes);

/// <summary>A place for one part.</summary>
internal sealed record Place(string Name, string Area, PlaceType Type);

internal enum PlaceType
{
    Waiting,
    Machine,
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
