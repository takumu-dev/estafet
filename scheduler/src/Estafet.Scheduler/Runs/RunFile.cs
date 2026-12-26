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
    IReadOnlyList<Part> Parts);

/// <summary>An arm. It reaches all places in its area.</summary>
internal sealed record Arm(string Name, string Area, ArmApi Api);

internal enum ArmApi
{
    Grpc,
}

/// <summary>A machine. Its place for a part has the same name.</summary>
internal sealed record Machine(string Name, string Area, MachineType Type);

internal enum MachineType
{
    Inspection,
}

/// <summary>A place for one part.</summary>
internal sealed record Place(string Name, string Area, PlaceType Type);

internal enum PlaceType
{
    Waiting,
    Machine,
}

/// <summary>A process program of a machine type.</summary>
internal sealed record ProcessProgram(MachineType MachineType, int Number, TimeSpan Duration);

/// <summary>A part, and its way through the factory.</summary>
internal sealed record Part(
    string Name,
    string Type,
    string Start,
    IReadOnlyList<RouteStep> Steps,
    PlaceType EndType);

/// <summary>One process of a part.</summary>
internal sealed record RouteStep(MachineType MachineType, int Program);
