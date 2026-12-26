using Opc.Ua;
using Opc.Ua.ISA95.JobControl.V2;
using ObjectIds = Opc.Ua.ObjectIds;

namespace Estafet.Scheduler.Plugins.CncOpcUa;

/// <summary>A CNC machine with the API in api/cnc-opcua/README.md.</summary>
internal sealed class OpcUaCnc(
    string name, Uri address, ConnectionKeeper connections, IRunClock clock) : IMachine
{
    private const string _machinery = "http://opcfoundation.org/UA/Machinery/";
    private const string _jobs = "http://opcfoundation.org/UA/Machinery/Jobs/";
    private const string _jobControl = "http://opcfoundation.org/UA/ISA95-JOBCONTROL_V2/";

    // The names of the objects in OPC 40001-1 and OPC 40001-3.
    private static readonly ObjectName[] _machines = [new(_machinery, "Machines")];
    private static readonly ObjectName[] _jobManagement =
        [new(_machinery, "MachineryBuildingBlocks"), new(_jobs, "JobManagement")];

    private static readonly ObjectName[] _control = [new(_jobs, "JobOrderControl")];
    private static readonly ObjectName[] _responses =
        [new(_jobs, "JobOrderResults"), new(_jobControl, "JobOrderResponseList")];

    public string Name => name;

    /// <summary>Each order has its own connection, so there is nothing to close.</summary>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) =>
        connections.WaitUntilAnswerAsync(AnswersAsync, cancellationToken);

    public async Task<OrderReport> ProcessAsync(
        ProcessOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken)
    {
        using AnswerHold hold = new(clock);
        return await connections.FollowAsync(
            (receive, cancellation) => ConnectAsync(order, hold, receive, cancellation),
            onReport,
            cancellationToken);
    }

    private static async Task<bool> HasJobManagementAsync(
        OpcUaConnection connection, CancellationToken cancellationToken) =>
        await FindJobManagementAsync(connection, cancellationToken) is not null;

    /// <summary>A server can also show machines and other objects without a job management.</summary>
    private static async Task<JobManagement?> FindJobManagementAsync(
        OpcUaConnection connection, CancellationToken cancellationToken)
    {
        if (await connection.FindAsync(ObjectIds.ObjectsFolder, _machines, cancellationToken)
            is not NodeId machines)
        {
            return null;
        }

        foreach (NodeId machine in await connection.ListAsync(machines, cancellationToken))
        {
            if (await connection.FindAsync(machine, _jobManagement, cancellationToken)
                    is NodeId management
                && await connection.FindAsync(management, _control, cancellationToken)
                    is NodeId control
                && await connection.FindAsync(management, _responses, cancellationToken)
                    is NodeId responses)
            {
                return new JobManagement(control, responses);
            }
        }

        return null;
    }

    private Task<OpcUaConnection> OpenAsync(CancellationToken cancellationToken) =>
        OpcUaConnection.OpenAsync(
            address, types => types.AddOpcUaISA95JobControlV2(), cancellationToken);

    private async Task<bool> AnswersAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using OpcUaConnection connection = await OpenAsync(cancellationToken);
            return await HasJobManagementAsync(connection, cancellationToken);
        }
        catch (Exception error) when (OpcUaConnection.IsProblem(error, cancellationToken))
        {
            return false;
        }
    }

    private async Task<ConnectionEnd> ConnectAsync(
        ProcessOrder order,
        AnswerHold hold,
        Action<OrderReport> receive,
        CancellationToken cancellationToken)
    {
        try
        {
            await using OpcUaConnection connection = await OpenAsync(cancellationToken);
            return await FindJobManagementAsync(connection, cancellationToken) is JobManagement jobs
                ? await StartAndFollowAsync(
                    connection, jobs, order, hold, receive, cancellationToken)
                : new ConnectionEnd.Lost("The server has no machine with a job management.");
        }
        catch (Exception error) when (OpcUaConnection.IsProblem(error, cancellationToken))
        {
            hold.Ask();
            return new ConnectionEnd.Lost(OpcUaConnection.ReasonOf(error));
        }
    }

    private static async Task<ConnectionEnd> StartAndFollowAsync(
        OpcUaConnection connection,
        JobManagement jobs,
        ProcessOrder order,
        AnswerHold hold,
        Action<OrderReport> receive,
        CancellationToken cancellationToken)
    {
        await using IAsyncEnumerator<Variant> responses = connection
            .FollowAsync(jobs.Responses, cancellationToken)
            .GetAsyncEnumerator(cancellationToken);
        // The first value shows that the machine sends its changes. Only then no state can be missed.
        bool isOpen = await responses.MoveNextAsync();
        ISA95JobOrderReceiverObjectTypeClient control =
            new(connection.Session, jobs.Control, OpcUaConnection.Telemetry);
        // A repeat after a lost connection is safe: the machine knows the number.
        ulong status = await control.StoreAndStartAsync(
            CncMessages.JobOrder(order), comment: [], cancellationToken);
        if (CncMessages.Refusal(status, order) is ConnectionEnd refusal)
        {
            return refusal;
        }

        hold.Answered();
        while (isOpen)
        {
            switch (CncMessages.Report(responses.Current, order))
            {
                case { IsFinal: true } last:
                    return new ConnectionEnd.Ended(last);
                case OrderReport report:
                    receive(report);
                    break;
                default:
                    // The value is older than the order.
                    break;
            }

            isOpen = await responses.MoveNextAsync();
        }

        hold.Ask();
        return new ConnectionEnd.Lost("The machine closed the connection.");
    }

    /// <summary>The objects that the plugin uses.</summary>
    /// <param name="Control">It has the method StoreAndStart.</param>
    /// <param name="Responses">The variable JobOrderResponseList.</param>
    private sealed record JobManagement(NodeId Control, NodeId Responses);
}
