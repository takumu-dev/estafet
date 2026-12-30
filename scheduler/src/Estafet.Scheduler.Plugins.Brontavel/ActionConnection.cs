using Rcl;
using Rcl.Actions;
using Rcl.Graph;
using Rosidl.Runtime;

namespace Estafet.Scheduler.Plugins.Brontavel;

/// <summary>How a goal ended for the client.</summary>
/// <typeparam name="TResult">The result of the action.</typeparam>
internal abstract record GoalEnd<TResult>
{
    /// <summary>The server sent the result.</summary>
    public sealed record Succeeded(TResult Result) : GoalEnd<TResult>;

    /// <summary>The server ended the goal without a result.</summary>
    public sealed record Aborted : GoalEnd<TResult>;

    /// <summary>The server is away, and the state of the goal is not known.</summary>
    public sealed record Lost(string Reason) : GoalEnd<TResult>;
}

/// <summary>
/// The connection to the server of one ROS 2 action. ROS 2 has no connection between two programs, so
/// this class looks at the list of all programs in the network.
/// </summary>
internal sealed class ActionConnection<TAction, TGoal, TResult, TFeedback> : IAsyncDisposable
    where TAction : IAction<TGoal, TResult, TFeedback>
    where TGoal : IActionGoal
    where TResult : IActionResult
    where TFeedback : IActionFeedback
{
    // A program needs some time to find the others. For a repeat, the plugin asks again later.
    private static readonly TimeSpan _searchLimit = TimeSpan.FromSeconds(5);
    // A server accepts a goal immediately, and its work comes later.
    private static readonly TimeSpan _acceptLimit = TimeSpan.FromSeconds(5);
    private readonly string _name;
    private readonly TimeProvider _realTime;
    // Without a synchronization context, the code after an answer does not stop the loop of ROS 2.
    private readonly RclContext _context = new(useSynchronizationContext: false);
    private readonly IRclNode _node;
    private readonly IActionClient<TGoal, TResult, TFeedback> _client;

    /// <param name="nodeName">The name of this program in the ROS 2 network.</param>
    /// <param name="name">The full name of the action, for example "/arm_1/move_part".</param>
    /// <param name="realTime">The time of the computer.</param>
    public ActionConnection(string nodeName, string name, TimeProvider realTime)
    {
        _name = name;
        _realTime = realTime;
        _node = _context.CreateNode(nodeName);
        _client = _node.CreateActionClient<TAction, TGoal, TResult, TFeedback>(name);
    }

    public bool HasServer => _client.IsServerAvailable;

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        _node.Dispose();
        await _context.DisposeAsync();
    }

    /// <summary>Sends a goal and waits for its end. The feedback has no effect.</summary>
    /// <param name="goal">The goal.</param>
    /// <param name="onAccepted">The server has the goal and works on it.</param>
    /// <param name="cancellationToken">Ends the wait. The library then asks the server to cancel the
    /// goal.</param>
    public async Task<GoalEnd<TResult>> DoAsync(
        TGoal goal, Action onAccepted, CancellationToken cancellationToken)
    {
        if (!await FindServerAsync(cancellationToken))
        {
            return NoServer();
        }

        using var away = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using CancellationTokenSource accept = new(_acceptLimit, _realTime);
        using var noAnswer =
            CancellationTokenSource.CreateLinkedTokenSource(away.Token, accept.Token);
        using IDisposable watch = _node.Graph.Subscribe(new ServerWatch(_name, away));
        // The watch sees only a server that goes away after this moment.
        if (!HasServer)
        {
            return NoServer();
        }

        try
        {
            using IActionGoalContext<TResult, TFeedback> sent =
                await _client.SendGoalAsync(goal, noAnswer.Token);
            onAccepted();
            ActionResult<TResult> end = await sent.GetResultWithStatusAsync(away.Token);
            return end switch
            {
                { Status: ActionGoalStatus.Succeeded, Result: TResult result } =>
                    new GoalEnd<TResult>.Succeeded(result),
                // The server that accepted the goal stopped, or a new one is in its place.
                { Status: ActionGoalStatus.Unknown } =>
                    new GoalEnd<TResult>.Lost($"The server of the action {_name} forgot the goal."),
                _ => new GoalEnd<TResult>.Aborted(),
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new GoalEnd<TResult>.Lost(away.IsCancellationRequested
                ? $"The server of the action {_name} went away."
                : $"The server of the action {_name} did not answer.");
        }
        catch (RclException error)
        {
            return new GoalEnd<TResult>.Lost(error.Message);
        }
    }

    private async Task<bool> FindServerAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = new(_searchLimit, _realTime);
        using var either =
            CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
        try
        {
            await _client.WaitForServerAsync(either.Token);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private GoalEnd<TResult>.Lost NoServer() => new($"The action {_name} has no server.");

    /// <summary>Cancels the work when the server of an action goes away.</summary>
    private sealed class ServerWatch(string action, CancellationTokenSource work)
        : IObserver<RosGraphEvent>
    {
        public void OnNext(RosGraphEvent value)
        {
            if (value is ActionServerDisappearedEvent gone && gone.ActionServer.Action.Name == action)
            {
                work.Cancel();
            }
        }

        public void OnError(Exception error)
        {
            // The list of programs sends no errors.
        }

        public void OnCompleted()
        {
            // This program closes its connection.
        }
    }
}
