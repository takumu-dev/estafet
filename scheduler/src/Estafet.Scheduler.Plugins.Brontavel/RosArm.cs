using Rosidl.Messages.EstafetArm;

namespace Estafet.Scheduler.Plugins.Brontavel;

/// <summary>An arm with the API in api/arm-ros2/README.md.</summary>
internal sealed class RosArm(
    string name, string rosNamespace, TimeProvider realTime, IRunClock clock) : IArm
{
    private readonly ConnectionKeeper _connections = new(realTime);
    private readonly
        ActionConnection<MovePartAction, MovePartActionGoal, MovePartActionResult, MovePartActionFeedback>
        _action = new("scheduler", $"{rosNamespace}/move_part", realTime);

    public string Name => name;

    public ValueTask DisposeAsync() => _action.DisposeAsync();

    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) =>
        _connections.WaitUntilAnswerAsync(_ => Task.FromResult(_action.HasServer), cancellationToken);

    public async Task<OrderReport> MoveAsync(
        MoveOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken)
    {
        using AnswerHold hold = new(clock);
        return await _connections.FollowAsync(
            (receive, cancellation) => SendAsync(order, hold, receive, cancellation),
            onReport,
            cancellationToken);
    }

    /// <summary>The arm knows the number of the order, so a repeat after a lost connection is safe.
    /// </summary>
    private async Task<ConnectionEnd> SendAsync(
        MoveOrder order,
        AnswerHold hold,
        Action<OrderReport> receive,
        CancellationToken cancellationToken)
    {
        void Accept()
        {
            receive(new OrderReport(OrderState.Running));
            hold.Answered();
        }

        switch (await _action.DoAsync(
            new MovePartActionGoal(order.Number, order.Part, order.From, order.To),
            Accept,
            cancellationToken))
        {
            case GoalEnd<MovePartActionResult>.Succeeded(MovePartActionResult result):
                return new ConnectionEnd.Ended(Translate(result));
            case GoalEnd<MovePartActionResult>.Aborted:
                return new ConnectionEnd.Ended(
                    OrderReport.Failed("The arm ended the order without a result."));
            case GoalEnd<MovePartActionResult>.Lost(string reason):
                hold.Ask();
                return new ConnectionEnd.Lost(reason);
            default:
                throw new InvalidOperationException("The end of the goal is unknown.");
        }
    }

    private static OrderReport Translate(MovePartActionResult result) =>
        // The arm did not accept the order, so the times have no value.
        result.AcceptedAt == 0
            ? OrderReport.Failed(result.Failure)
            : new OrderReport(
                result.Failure.Length == 0 ? OrderState.Done : OrderState.Failed,
                TimeSpan.FromSeconds(result.AcceptedAt),
                TimeSpan.FromSeconds(result.EndedAt),
                Failure: result.Failure.Length == 0 ? null : result.Failure);
}
