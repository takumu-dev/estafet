using System.Runtime.CompilerServices;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Client.Subscriptions;
using Opc.Ua.Client.Subscriptions.Streaming;
using MonitoredItemOptions = Opc.Ua.Client.Subscriptions.MonitoredItems.MonitoredItemOptions;
using SubscriptionOptions = Opc.Ua.Client.Subscriptions.SubscriptionOptions;

namespace Estafet.Scheduler.Plugins.CncOpcUa;

/// <summary>The name of an object in a server. The number of a namespace can be different in each
/// server, so this name has the full text.</summary>
internal readonly record struct ObjectName(string Namespace, string Name);

/// <summary>
/// One connection to an OPC UA server, without encryption and without a user. It knows no device. It
/// does not connect again: <see cref="ConnectionKeeper"/> makes a new one.
/// </summary>
internal sealed class OpcUaConnection : IAsyncDisposable
{
    private const string _name = "Estafet scheduler";
    private const int _maxWaitingValues = 10;
    private static readonly TimeSpan _answerLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _aliveInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _sessionLimit = TimeSpan.FromSeconds(60);

    // With an interval of 0, some servers send nothing while no value changes. The request of the
    // client then becomes too old during a long job, and the end of the job comes a second late. With
    // these values, such a server sends an empty message after 0.2 s.
    private static readonly SubscriptionOptions _subscription = new()
    {
        PublishingInterval = TimeSpan.FromMilliseconds(10),
        KeepAliveCount = 20,
        // The server ends the subscription when the client asks for nothing during 30 s.
        LifetimeCount = 3000,
    };

    // The scheduler writes its own messages about lost connections.
    private static readonly ITelemetryContext _telemetry = DefaultTelemetry.Create(_ => { });

    private static readonly ApplicationConfiguration _application = new(_telemetry)
    {
        ApplicationName = _name,
        ApplicationType = ApplicationType.Client,
        ClientConfiguration = new ClientConfiguration(),
        TransportQuotas = new TransportQuotas
        {
            OperationTimeout = (int)_answerLimit.TotalMilliseconds,
        },
    };

    private readonly CancellationTokenSource _lost = new();

    private OpcUaConnection(ISession session)
    {
        Session = session;
        session.KeepAliveInterval = (int)_aliveInterval.TotalMilliseconds;
        session.KeepAlive += OnKeepAlive;
    }

    /// <summary>For the generated clients of the object types.</summary>
    public ISession Session { get; }

    public static ITelemetryContext Telemetry => _telemetry;

    /// <summary>Opens a connection.</summary>
    /// <param name="address">The address with the scheme opc.tcp.</param>
    /// <param name="addTypes">Adds the types of the messages that are not in the base standard.
    /// </param>
    /// <param name="cancellationToken">Ends the wait.</param>
    public static async Task<OpcUaConnection> OpenAsync(
        Uri address,
        Action<IEncodeableFactoryBuilder> addTypes,
        CancellationToken cancellationToken)
    {
        EndpointDescription description = new(address.AbsoluteUri)
        {
            SecurityMode = MessageSecurityMode.None,
            SecurityPolicyUri = SecurityPolicies.None,
        };
        DefaultSessionFactory sessions = new(_telemetry)
        {
            // Without it, the session has only the older type of subscriptions.
            SubscriptionEngineFactory = new DefaultSubscriptionEngineFactory(),
        };
        ConfiguredEndpoint endpoint = new(
            null, description, EndpointConfiguration.Create(_application));
        await endpoint.UpdateFromServerAsync(_application, _telemetry, cancellationToken);
        // The server tells its own address, which can be wrong on the other side of a network.
        endpoint.EndpointUrl = address;
        ISession session = await sessions.CreateAsync(
            _application,
            endpoint,
            updateBeforeConnect: false,
            _name,
            (uint)_sessionLimit.TotalMilliseconds,
            identity: null,
            preferredLocales: default,
            cancellationToken);
        IEncodeableFactoryBuilder types = session.MessageContext.Factory.Builder;
        addTypes(types);
        types.Commit();
        return new OpcUaConnection(session);
    }

    /// <summary>
    /// Tells if the connection or the server is the problem, and not a stop of the scheduler. The
    /// library can also report a lost connection as a cancelled wait.
    /// </summary>
    /// <param name="error">What the library threw.</param>
    /// <param name="cancellationToken">The token of the call.</param>
    public static bool IsProblem(Exception error, CancellationToken cancellationToken) =>
        error is ServiceResultException or IOException
        || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    /// <summary>Returns the reason of a problem with a connection.</summary>
    /// <param name="error">What the library threw.</param>
    public static string ReasonOf(Exception error) =>
        error is ServiceResultException ? error.Message : "The other program does not answer.";

    /// <summary>Finds an object by its names, from the start object to the object.</summary>
    /// <returns>The object, or null if the server does not have it.</returns>
    public async Task<NodeId?> FindAsync(
        NodeId start, IEnumerable<ObjectName> path, CancellationToken cancellationToken)
    {
        List<RelativePathElement> elements = [];
        foreach (ObjectName name in path)
        {
            int index = Session.NamespaceUris.GetIndex(name.Namespace);
            if (index < 0)
            {
                return null;
            }

            elements.Add(new RelativePathElement
            {
                ReferenceTypeId = ReferenceTypeIds.HierarchicalReferences,
                IncludeSubtypes = true,
                TargetName = new QualifiedName(name.Name, (ushort)index),
            });
        }

        BrowsePath question = new()
        {
            StartingNode = start,
            RelativePath = new RelativePath { Elements = elements.ToArray() },
        };
        TranslateBrowsePathsToNodeIdsResponse answer =
            await Session.TranslateBrowsePathsToNodeIdsAsync(
                null, new[] { question }, cancellationToken);
        BrowsePathResult result = answer.Results[0];
        return StatusCode.IsGood(result.StatusCode) && result.Targets.Count > 0
            ? ExpandedNodeId.ToNodeId(result.Targets[0].TargetId, Session.NamespaceUris)
            : null;
    }

    /// <summary>Returns the objects in an object.</summary>
    public async Task<IReadOnlyList<NodeId>> ListAsync(
        NodeId parent, CancellationToken cancellationToken)
    {
        Browser browser = new(Session)
        {
            ReferenceTypeId = ReferenceTypeIds.HierarchicalReferences,
            IncludeSubtypes = true,
            NodeClassMask = (int)NodeClass.Object,
        };
        List<NodeId> children = [];
        foreach (ReferenceDescription child in await browser.BrowseAsync(parent, cancellationToken))
        {
            children.Add(ExpandedNodeId.ToNodeId(child.NodeId, Session.NamespaceUris));
        }

        return children;
    }

    /// <summary>
    /// Returns the present value of a variable, and then each change of it. A lost
    /// connection ends this with an exception, see <see cref="IsProblem"/>.
    /// </summary>
    public async IAsyncEnumerable<Variant> FollowAsync(
        NodeId variable, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!Session.TryGetSubscriptionManager(out ISubscriptionManager? manager))
        {
            throw new InvalidOperationException("The library has no subscriptions.");
        }

        using var either = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, _lost.Token);
        await using StreamingSubscription subscription = new(manager, _subscription);
        MonitoredItemOptions options = new()
        {
            SamplingInterval = TimeSpan.Zero,
            QueueSize = _maxWaitingValues,
        };
        await foreach (DataValueChange change in subscription.SubscribeDataChangesAsync(
            variable, options, either.Token))
        {
            yield return change.Value.WrappedValue;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Session.KeepAlive -= OnKeepAlive;
        await Session.DisposeAsync();
        _lost.Dispose();
    }

    private void OnKeepAlive(ISession session, KeepAliveEventArgs answer)
    {
        if (ServiceResult.IsBad(answer.Status))
        {
            _lost.Cancel();
        }
    }
}
