using System.Globalization;
using Opc.Ua;
using Opc.Ua.ISA95.JobControl.V2;

namespace Estafet.Scheduler.Plugins.Frasmark;

/// <summary>Translates between the messages in api/cnc-opcua/README.md and the words of the
/// scheduler.</summary>
internal static class CncMessages
{
    // The bits of the ReturnStatus. The first two are from OPC 10031-4, and the others are free there.
    private const ulong _noError = 1UL << 0;
    private const ulong _notValid = 1UL << 32;
    private const ulong _busy = 1UL << 33;
    private const ulong _noPart = 1UL << 34;
    private const ulong _unknownProgram = 1UL << 35;
    private const ulong _notNow = 1UL << 36;

    // The state numbers of OPC 10031-4.
    private const uint _allowedToStart = 2;
    private const uint _running = 3;
    private const uint _ended = 5;
    private const uint _aborted = 6;

    /// <summary>Makes the message that starts a job.</summary>
    public static ISA95JobOrderDataType JobOrder(ProcessOrder order) => new()
    {
        EncodingMask = (uint)(ISA95JobOrderDataTypeFields.JobOrderParameters
            | ISA95JobOrderDataTypeFields.MaterialRequirements),
        JobOrderID = Id(order),
        JobOrderParameters = new[]
        {
            new ISA95ParameterDataType { ID = "Program", Value = new Variant((uint)order.Program) },
        },
        MaterialRequirements = new[]
        {
            new ISA95MaterialDataType
            {
                EncodingMask = (uint)ISA95MaterialDataTypeFields.MaterialLotID,
                MaterialLotID = order.Part,
            },
        },
    };

    /// <summary>Translates the ReturnStatus of a start.</summary>
    /// <returns>Null if the machine has the job.</returns>
    public static ConnectionEnd? Refusal(ulong status, ProcessOrder order) => status switch
    {
        _noError => null,
        // The same call can succeed later, so this is the same as a lost connection.
        _ when (status & _notNow) != 0 =>
            new ConnectionEnd.Lost("The machine cannot start a job now."),
        _ when (status & _busy) != 0 => Refused("The machine is busy with a different job."),
        _ when (status & _noPart) != 0 => Refused($"The part {order.Part} is not in the machine."),
        _ when (status & _unknownProgram) != 0 =>
            Refused($"The machine does not know the program {order.Program}."),
        _ when (status & _notValid) != 0 =>
            Refused("The machine says that the job order is not valid."),
        _ => Refused($"The machine refused the job with the status {status}."),
    };

    /// <summary>Finds the state of an order in the value of JobOrderResponseList.</summary>
    /// <returns>Null if the list does not have the order.</returns>
    public static OrderReport? Report(Variant responses, ProcessOrder order)
    {
        if (responses.TryGetStructure(out ArrayOf<ISA95JobResponseDataType> all))
        {
            foreach (ISA95JobResponseDataType response in all)
            {
                if (response.JobOrderID == Id(order))
                {
                    return Report(response);
                }
            }
        }

        return null;
    }

    private static string Id(ProcessOrder order) =>
        order.Number.ToString(CultureInfo.InvariantCulture);

    private static ConnectionEnd.Ended Refused(string reason) => new(OrderReport.Failed(reason));

    private static OrderReport Report(ISA95JobResponseDataType response)
    {
        uint number = response.JobState.Count > 0 ? response.JobState[0].StateNumber : 0;
        OrderState? state = number switch
        {
            _allowedToStart => OrderState.Accepted,
            _running => OrderState.Running,
            _ended => OrderState.Done,
            _aborted => OrderState.Failed,
            _ => null,
        };
        return state is OrderState known
            ? new OrderReport(
                known,
                AcceptedAt: Time(response, "AcceptedAt"),
                EndedAt: Time(response, "EndedAt"),
                Failure: known is OrderState.Failed ? Reason(response) : null)
            : OrderReport.Failed($"The machine gave the unknown state {number} for the job.");
    }

    private static TimeSpan? Time(ISA95JobResponseDataType response, string name) =>
        Find(response, name).TryGetValue(out double seconds)
            ? TimeSpan.FromSeconds(seconds)
            : null;

    private static string Reason(ISA95JobResponseDataType response) =>
        Find(response, "ReasonForStateChange").TryGetValue(out LocalizedText text)
            && !string.IsNullOrWhiteSpace(text.Text)
            ? text.Text
            : "The machine gave no reason.";

    private static Variant Find(ISA95JobResponseDataType response, string name)
    {
        foreach (ISA95ParameterDataType parameter in response.JobResponseData)
        {
            if (parameter.ID == name)
            {
                return parameter.Value;
            }
        }

        return Variant.Null;
    }
}
