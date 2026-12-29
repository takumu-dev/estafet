using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Estafet.Scheduler.Plugins.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.ISA95.JobControl.V2;
using Opc.Ua.Server;
using Opc.Ua.Server.Fluent;
using Opc.Ua.Server.Hosting;
using DataTypeIds = Opc.Ua.DataTypeIds;
using ObjectIds = Opc.Ua.ObjectIds;

namespace Estafet.Scheduler.Plugins.CncOpcUa.Tests;

/// <summary>A CNC with a real OPC UA server. Its messages are the examples in
/// api/cnc-opcua/examples/, and the tests of the CNC use the same files.</summary>
internal sealed class TestCnc : TestDevice
{
    /// <summary>The server uses this interval when a client asks for 0, in milliseconds.</summary>
    public const int ShortestInterval = 1;

    public const ulong NoError = 1;
    public const ulong Busy = (1UL << 4) | (1UL << 33);
    public const ulong NotNow = (1UL << 4) | (1UL << 36);

    private const string _jobControl = "http://opcfoundation.org/UA/ISA95-JOBCONTROL_V2/";
    private const string _machinery = "http://opcfoundation.org/UA/Machinery/";
    private const string _jobs = "http://opcfoundation.org/UA/Machinery/Jobs/";

    // The number of the method in the type. The client library calls the method with it.
    private const uint _storeAndStart = 7004;

    private static readonly TimeSpan _startLimit = TimeSpan.FromSeconds(30);
    private readonly Lock _lock = new();
    private readonly List<ISA95JobOrderDataType> _orders = [];
    private readonly BaseDataVariableState _responses = new(null);
    private readonly DirectoryInfo _certificates =
        Directory.CreateTempSubdirectory("estafet-test-cnc-");

    // The host does not wait for the start of the server.
    private readonly TaskCompletionSource _isStarted =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly IHost _host;
    private readonly TcpRelay _relay;
    private ISystemContext? _context;
    private IServerInternal? _server;
    private OrderState _state = OrderState.Accepted;

    private TestCnc()
    {
        // The relay has its own port before the server looks for one, so they are always different.
        _relay = new TcpRelay(FreePort);
        int port = _relay.ServerPort;
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(null);
        _ = builder.Logging.ClearProviders();
        _ = builder.Services.AddOpcUa().AddServer(server =>
        {
            server.ApplicationName = "Test CNC";
            server.ApplicationUri = "urn:estafet:test-cnc";
            server.EndpointUrls.Add(
                string.Create(CultureInfo.InvariantCulture, $"opc.tcp://127.0.0.1:{port}"));
            server.PkiRoot = _certificates.FullName;
            server.ServeClientsDuringStartupTasks = true;
            server.AnonymousAccess = AnonymousAccess.Unrestricted;
            server.IncludeSignAndEncryptPolicies = false;
            server.IncludeUnsecurePolicyNone = true;
            server.ConfigureBuilder = builder => builder
                .SetMinPublishingInterval(ShortestInterval)
                .SetPublishingResolution(ShortestInterval);
            server.UserTokenPolicies.Add(
                new OpcUaUserTokenPolicy { TokenType = UserTokenType.Anonymous });
        })
            .AddNodeManager(_jobControl, AddMachine)
            .AddStartupTask((_, server, _) =>
            {
                _server = (IServerInternal)server;
                _isStarted.SetResult();
                return ValueTask.CompletedTask;
            });
        _host = builder.Build();
    }

    public static ServiceMessageContext Messages { get; } = MakeMessages();

    public override string Address =>
        string.Create(CultureInfo.InvariantCulture, $"opc.tcp://127.0.0.1:{_relay.Port}");

    public override IReadOnlyList<int> OrderNumbers =>
        [.. Orders.Select(order => int.Parse(order.JobOrderID ?? "", CultureInfo.InvariantCulture))];

    public IReadOnlyList<ISA95JobOrderDataType> Orders
    {
        get
        {
            lock (_lock)
            {
                return [.. _orders];
            }
        }
    }

    /// <summary>For each client that follows the jobs: the publishing interval in milliseconds, and
    /// the number of intervals until the server sends an empty message.</summary>
    public IReadOnlyList<(double Interval, uint Count)> Subscriptions =>
        [.. (_server ?? throw new InvalidOperationException("Not started."))
            .SubscriptionManager.GetSubscriptions()
            .Select(subscription => subscription.ReadDiagnostics(
                values => (values.PublishingInterval, values.MaxKeepAliveCount)))];

    /// <summary>The ReturnStatus of the next calls.</summary>
    public ulong Status { get; set; } = NoError;

    public static async Task<TestCnc> StartAsync()
    {
        TestCnc cnc = new();
        await cnc._host.StartAsync(TestContext.Current.CancellationToken);
        // The server says nothing when it cannot start.
        await cnc._isStarted.Task.WaitAsync(_startLimit, TestContext.Current.CancellationToken);
        return cnc;
    }

    /// <summary>Reads an example in the JSON encoding of OPC UA.</summary>
    public static T Example<T>(string name)
        where T : IEncodeable, new()
    {
        string json = File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "cnc-opcua", $"{name}.json"));
        using JsonDecoder decoder = new(json, Messages);
        T message = new();
        message.Decode(decoder);
        return message;
    }

    public override void Show(OrderState state)
    {
        lock (_lock)
        {
            _state = state;
            WriteResponses();
        }
    }

    public override void RefuseOrders() => Status = Busy;

    public override void Disconnect() => _relay.Cut();

    public override void Reconnect() => _relay.Repair();

    public override void ReconnectWithoutAnswers() => _relay.RepairWithoutData();

    public override async ValueTask DisposeAsync()
    {
        await _relay.DisposeAsync();
        await _host.StopAsync(CancellationToken.None);
        _host.Dispose();
        _certificates.Delete(recursive: true);
    }

    private static ServiceMessageContext MakeMessages()
    {
        var messages = ServiceMessageContext.CreateEmpty(OpcUaConnection.Telemetry);
        messages.Factory.Builder.AddOpcUaISA95JobControlV2().Commit();
        return messages;
    }

    private static int FreePort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private void AddMachine(INodeManagerBuilder builder)
    {
        _context = builder.Context;
        builder.Context.EncodeableFactory.Builder.AddOpcUaISA95JobControlV2().Commit();
        ushort machinery = builder.Context.NamespaceUris.GetIndexOrAppend(_machinery);
        ushort jobs = builder.Context.NamespaceUris.GetIndexOrAppend(_jobs);
        ushort own = builder.DefaultNamespaceIndex;

        NodeId Add(string name, ushort space, NodeId parent) =>
            builder.AddObject(new QualifiedName(name, space), parent).Node.NodeId;

        NodeId machines = Add("Machines", machinery, ObjectIds.ObjectsFolder);
        // A client must find the machine that has a job management.
        _ = Add("robot-1", own, machines);
        NodeId machine = Add("cnc-1", own, machines);
        NodeId blocks = Add("MachineryBuildingBlocks", machinery, machine);
        NodeId management = Add("JobManagement", jobs, blocks);
        NodeId control = Add("JobOrderControl", jobs, management);
        NodeId results = Add("JobOrderResults", jobs, management);
        MethodState method = new(null)
        {
            NodeId = new NodeId(_storeAndStart, own),
            BrowseName = new QualifiedName("StoreAndStart", own),
            Executable = true,
            UserExecutable = true,
        };
        _ = builder.Add(method, control)
            .AddInputArguments(
                new Argument("JobOrder", DataTypeIds.Structure, ValueRanks.Scalar, ""),
                new Argument(
                    "Comment", DataTypeIds.LocalizedText, ValueRanks.OneDimension, ""))
            .AddOutputArguments(
                new Argument("ReturnStatus", DataTypeIds.UInt64, ValueRanks.Scalar, ""))
            .OnCall(StoreAndStart);
        _responses.NodeId = new NodeId("responses", own);
        _responses.BrowseName = new QualifiedName("JobOrderResponseList", own);
        _responses.DataType = DataTypeIds.BaseDataType;
        _responses.ValueRank = ValueRanks.OneDimension;
        _responses.AccessLevel = AccessLevels.CurrentRead;
        _responses.UserAccessLevel = AccessLevels.CurrentRead;
        WriteResponses();
        _ = builder.Add(_responses, results);
    }

    private ServiceResult StoreAndStart(
        ISystemContext context,
        MethodState method,
        NodeId machine,
        ArrayOf<Variant> inputs,
        List<Variant> outputs)
    {
        lock (_lock)
        {
            _orders.Add(inputs[0].GetStructure<ISA95JobOrderDataType>());
            outputs.Clear();
            outputs.Add(new Variant(Status));
            WriteResponses();
            return ServiceResult.Good;
        }
    }

    /// <summary>The machine shows a job only if it accepted one.</summary>
    private void WriteResponses()
    {
        ArrayOf<ISA95JobResponseDataType> responses = _orders.Count > 0 && Status == NoError
            ? [Example<ISA95JobResponseDataType>(_state switch
            {
                OrderState.Accepted => "accepted",
                OrderState.Running => "running",
                OrderState.Done => "done",
                _ => "failed",
            })]
            : [];
        _responses.Value = Variant.FromStructure(responses);
        _responses.Timestamp = DateTime.UtcNow;
        if (_context is not null)
        {
            _responses.ClearChangeMasks(_context, includeChildren: false);
        }
    }
}
