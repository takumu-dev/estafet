using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.WebApi;

/// <summary>Gives the state of the run to the web page.</summary>
public interface IRunReader
{
    /// <summary>Reads the state of the run now.</summary>
    RunMessage Read();

    /// <summary>Reads one plan, or null for an unknown number.</summary>
    /// <param name="number">The number of the plan.</param>
    PlanMessage? ReadPlan(int number);
}

/// <summary>Gives the events of the run to the web page.</summary>
public interface IRunEventReader
{
    /// <summary>Reads the events from now on.</summary>
    /// <param name="cancellationToken">Ends the events.</param>
    IAsyncEnumerable<RunEventMessage> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>The GraphQL queries of the web page.</summary>
/// <param name="reader">The state of the run.</param>
public sealed class Query(IRunReader reader)
{
    /// <summary>Reads the state of the run now.</summary>
    [GraphQLDescription("The state of the run now.")]
    public RunMessage GetRun() => reader.Read();

    /// <summary>Reads one plan.</summary>
    /// <param name="number">The number of the plan.</param>
    [GraphQLDescription("One plan of the run, or null for an unknown number.")]
    public PlanMessage? GetPlan(int number) => reader.ReadPlan(number);
}

/// <summary>The GraphQL mutations of the web page.</summary>
/// <param name="parts">The spare parts of the run.</param>
public sealed class Mutation(IPartRelease parts)
{
    /// <summary>Releases the next spare part of a type.</summary>
    /// <param name="type">The type of the part.</param>
    [GraphQLDescription("Brings the next spare part of a type into the run.")]
    public ReleaseMessage ReleasePart(string type) => parts.Release(type) switch
    {
        Checked<string>.Valid(string part) => new ReleaseMessage(part, Refusal: null),
        Checked<string>.NotValid(string reason) => new ReleaseMessage(Part: null, reason),
        _ => throw new InvalidOperationException("The result of the release is unknown."),
    };
}

/// <summary>The GraphQL subscriptions of the web page.</summary>
/// <param name="reader">The events of the run.</param>
public sealed class Subscription(IRunEventReader reader)
{
    /// <summary>Opens the events for one web page.</summary>
    /// <param name="cancellationToken">Ends when the page closes the connection.</param>
    public IAsyncEnumerable<RunEventMessage> ReadRunEvents(CancellationToken cancellationToken) =>
        reader.ReadAsync(cancellationToken);

    /// <summary>Sends one event.</summary>
    /// <param name="runEvent">The event.</param>
    [Subscribe(With = nameof(ReadRunEvents))]
    [GraphQLDescription("The events of the run from now on.")]
    public RunEventMessage GetRunEvents([EventMessage] RunEventMessage runEvent) => runEvent;
}
