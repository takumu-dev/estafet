namespace Estafet.Scheduler.Tests;

/// <summary>The classes with speed limits for the planner. Each of them runs alone, because the solver
/// uses all processors, and other tests at the same time would make it slow.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SpeedTestGroup
{
    /// <summary>The name for the attribute of a class in this group.</summary>
    public const string Name = "Speed limits of the planner";
}
