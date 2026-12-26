namespace Estafet.Scheduler.Devices;

/// <summary>Move a part from one place to another. The number is unique in a run.</summary>
internal sealed record MoveOrder(int Number, string Part, string From, string To);

/// <summary>Process the part that is in the machine.</summary>
internal sealed record ProcessOrder(int Number, string Part, int Program);

/// <summary>The states of an order. Each adapter translates the words of its API into these.</summary>
internal enum OrderState
{
    Accepted,
    Running,
    Done,
    Failed,
}

/// <summary>What an inspection found.</summary>
internal enum PartResult
{
    Accepted,
    Rejected,
}

/// <summary>The state of an order at one time.</summary>
/// <param name="State">The state in the words that are the same for all devices.</param>
/// <param name="AcceptedAt">When the device accepted the order. A refused order has no time.</param>
/// <param name="EndedAt">When the order became done or failed.</param>
/// <param name="Detail">What the device does now, in its own words.</param>
/// <param name="Failure">Why the order failed.</param>
/// <param name="Result">What an inspection found.</param>
internal sealed record OrderReport(
    OrderState State,
    TimeSpan? AcceptedAt = null,
    TimeSpan? EndedAt = null,
    string? Detail = null,
    string? Failure = null,
    PartResult? Result = null)
{
    public bool IsFinal => State is OrderState.Done or OrderState.Failed;

    public static OrderReport Failed(string reason) => new(OrderState.Failed, Failure: reason);
}
