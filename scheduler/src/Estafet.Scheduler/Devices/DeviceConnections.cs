using Estafet.Scheduler.Runs;
using Grpc.Net.Client;

namespace Estafet.Scheduler.Devices;

/// <summary>
/// Makes the adapter for each device of a run. This is the only place that knows which adapter
/// belongs to which device API. The host name of a device is its name in the factory file.
/// </summary>
internal sealed class DeviceConnections(TimeProvider realTime) : IDisposable
{
    private const int _grpcPort = 50051;
    private const int _httpPort = 8080;
    private static readonly TimeSpan _reconnectPause = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan _connectLimit = TimeSpan.FromSeconds(5);
    private readonly List<IDisposable> _open = [];

    public DeviceSet Connect(RunFile run, IRunClock clock)
    {
        ConnectionKeeper keeper = new(realTime);
        return new DeviceSet(
            run.Arms.ToDictionary(arm => arm.Name, arm => ConnectArm(arm, keeper)),
            run.Machines.ToDictionary(
                machine => machine.Name, machine => ConnectMachine(machine, keeper, clock)));
    }

    public ClockFollower ConnectClock(Uri address, RunClock clock) =>
        new(new Estafet.Api.Clock.V1.Clock.ClockClient(OpenChannel(address)), clock, realTime);

    public void Dispose()
    {
        // First the clients, and then the handlers that they use.
        foreach (IDisposable connection in Enumerable.Reverse(_open))
        {
            connection.Dispose();
        }
    }

    private IArm ConnectArm(Arm arm, ConnectionKeeper keeper) => arm.Api switch
    {
        ArmApi.Grpc => new GrpcArm(
            arm.Name,
            new Estafet.Api.Arm.V1.Arm.ArmClient(OpenChannel(new Uri($"http://{arm.Name}:{_grpcPort}"))),
            keeper),
        _ => throw new NotSupportedException($"No adapter for the arm API {arm.Api}."),
    };

    private IMachine ConnectMachine(Machine machine, ConnectionKeeper keeper, IRunClock clock) =>
        machine.Type switch
        {
            MachineType.Inspection => new RestInspectionMachine(
                machine.Name, OpenHttp(new Uri($"http://{machine.Name}:{_httpPort}")), keeper, clock),
            _ => throw new NotSupportedException($"No adapter for the machine {machine.Type}."),
        };

    private GrpcChannel OpenChannel(Uri address)
    {
        var channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions
        {
            HttpHandler = OpenHandler(),
            ThrowOperationCanceledOnCancellation = true,
            // The library waits up to 2 minutes after a failed connection. That is longer than the
            // limit for an order. The scheduler has its own pause between two connections.
            InitialReconnectBackoff = _reconnectPause,
            MaxReconnectBackoff = _reconnectPause,
        });
        _open.Add(channel);
        return channel;
    }

    private HttpClient OpenHttp(Uri address)
    {
        HttpClient http = new(OpenHandler(), disposeHandler: false)
        {
            BaseAddress = address,
            Timeout = _connectLimit,
        };
        _open.Add(http);
        return http;
    }

    /// <summary>The pings find a connection that is open but dead.</summary>
    private SocketsHttpHandler OpenHandler()
    {
        SocketsHttpHandler handler = new()
        {
            ConnectTimeout = _connectLimit,
            KeepAlivePingDelay = _connectLimit,
            KeepAlivePingTimeout = _connectLimit,
        };
        _open.Add(handler);
        return handler;
    }
}
