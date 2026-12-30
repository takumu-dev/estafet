namespace Estafet.Scheduler.Plugins;

/// <summary>Move a part from one place to another.</summary>
/// <param name="Number">A positive number that is unique, also in later runs.</param>
/// <param name="Part">The name of the part.</param>
/// <param name="From">The place where the part is.</param>
/// <param name="To">The place where the part must go.</param>
public sealed record MoveOrder(int Number, string Part, string From, string To);

/// <summary>Process the part that is in the machine.</summary>
/// <param name="Number">A positive number that is unique, also in later runs.</param>
/// <param name="Part">The name of the part.</param>
/// <param name="Program">The number of the process program.</param>
public sealed record ProcessOrder(int Number, string Part, int Program);

/// <summary>Move a part between a cell of a rack and a transfer place in front of it.</summary>
/// <param name="Number">A positive number that is unique, also in later runs.</param>
/// <param name="Part">The name of the part.</param>
/// <param name="Row">The row of the cell. The lowest row is 1.</param>
/// <param name="Column">The column of the cell. Seen from the transfer places, the left column is 1.
/// </param>
public sealed record StorageOrder(int Number, string Part, int Row, int Column);

/// <summary>
/// Take a part from one area to a different one. A transport has three steps with the same number: a
/// vehicle comes, it drives with the part, and it is free again.
/// </summary>
/// <param name="Number">A positive number that is unique, also in later runs.</param>
/// <param name="Part">The name of the part.</param>
/// <param name="StartArea">The area where the part is.</param>
/// <param name="EndArea">The area where the part must go.</param>
public sealed record TransportOrder(int Number, string Part, string StartArea, string EndArea);

/// <summary>The states of an order. Each plugin translates the words of its API into these.</summary>
public enum OrderState
{
    /// <summary>The device has the order, and did not start.</summary>
    Accepted,

    /// <summary>The device does the order.</summary>
    Running,

    /// <summary>The order ended as planned. This is a last state.</summary>
    Done,

    /// <summary>The order ended with a problem, or the device refused it. This is a last state.
    /// </summary>
    Failed,
}

/// <summary>Tells if a part is good after a step. A device of each kind can give this result, and
/// the scheduler does not know how the device finds it.</summary>
public enum PartResult
{
    /// <summary>The part is good.</summary>
    Accepted,

    /// <summary>The part is not good.</summary>
    Rejected,
}

/// <summary>
/// The state of an order at one time. The times are those that the device gives, or empty. The
/// scheduler uses them only if the devices use the clock of the run. If not, or if they are empty, it
/// uses the time when it got the report.
/// </summary>
/// <param name="State">The state in the words that are the same for all devices.</param>
/// <param name="AcceptedAt">When the device accepted the order. A refused order has no time.</param>
/// <param name="EndedAt">When the order became done or failed.</param>
/// <param name="Detail">What the device does now, in its own words.</param>
/// <param name="Failure">Why the order failed.</param>
/// <param name="Result">Tells if the part is good after the step. It is empty when the device does not
/// check this.</param>
/// <param name="ExpectedEnd">When the device expects the end of the order. This time can change.
/// </param>
/// <param name="Vehicle">The name of the vehicle that does a transport.</param>
/// <param name="Place">The place where the vehicle is, or where it goes now. An arm can take a part
/// from this place, or put it there, when the vehicle waits.</param>
public sealed record OrderReport(
    OrderState State,
    TimeSpan? AcceptedAt = null,
    TimeSpan? EndedAt = null,
    string? Detail = null,
    string? Failure = null,
    PartResult? Result = null,
    TimeSpan? ExpectedEnd = null,
    string? Vehicle = null,
    string? Place = null)
{
    /// <summary>The order has no more states after this one.</summary>
    public bool IsFinal => State is OrderState.Done or OrderState.Failed;

    /// <summary>Makes the report of an order that failed.</summary>
    /// <param name="reason">Why the order failed.</param>
    public static OrderReport Failed(string reason) => new(OrderState.Failed, Failure: reason);
}
