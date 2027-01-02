using Estafet.Scheduler.Plugins.Testing;
using Rcl;
using Rcl.Actions;
using Rosidl.Messages.EstafetArm;

namespace Estafet.Scheduler.Plugins.Brontavel.Tests;

/// <summary>An arm program with the action in api/arm-ros2, in the ROS 2 network of this computer.
/// </summary>
internal sealed class TestArm
    : TestDevice, IActionGoalHandler<MovePartActionGoal, MovePartActionResult, MovePartActionFeedback>
{
    public const double AcceptedAt = 5;
    public const double EndedAt = 18.5;

    private readonly Lock _lock = new();
    private readonly List<MovePartActionGoal> _goals = [];
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private OrderState _state = OrderState.Running;
    private bool _refusesOrders;
    private RclContext? _context;
    private IRclNode? _node;
    private IActionServer? _server;

    public TestArm() => Reconnect();

    /// <summary>Tests can run at the same time, so each arm has its own name.</summary>
    public override string Address { get; } = $"/arm_{Guid.NewGuid():N}";

    public override IReadOnlyList<int> OrderNumbers => [.. Goals.Select(goal => goal.Order)];

    public IReadOnlyList<MovePartActionGoal> Goals
    {
        get
        {
            lock (_lock)
            {
                return [.. _goals];
            }
        }
    }

    /// <summary>The arm is in the network, but it does not answer until the end of the wait.</summary>
    public ManualResetEventSlim Answers { get; } = new(initialState: true);

    /// <summary>The arm got a goal. It can wait for <see cref="Answers"/> before it accepts the goal.
    /// </summary>
    public bool WasAsked { get; private set; }

    /// <summary>The arm ends the next goal without a result.</summary>
    public bool Aborts { get; set; }

    public override void Show(OrderState state)
    {
        lock (_lock)
        {
            _state = state;
            _changed.SetResult();
            _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public override void RefuseOrders() => _refusesOrders = true;

    public override void Disconnect()
    {
        _server?.Dispose();
        _node?.Dispose();
        _context?.Dispose();
        _context = null;
    }

    public override void Reconnect()
    {
        _context = new RclContext(useSynchronizationContext: false);
        _node = _context.CreateNode("arm", Address);
        // A goal can come while the library still creates the server, and the library then aborts it. On
        // the thread of the library, the server is complete before the first goal.
        _context.SynchronizationContext.Send(
            _ => _server = _node.CreateActionServer<
                MovePartAction, MovePartActionGoal, MovePartActionResult, MovePartActionFeedback>(
                "move_part", this),
            state: null);
    }

    /// <summary>Starts a new program, which knows no goal, and then stops the old one.</summary>
    public void StartAgain()
    {
        (IActionServer? server, IRclNode? node, RclContext? context) = (_server, _node, _context);
        Reconnect();
        // The programs need some time to find the new one.
        Thread.Sleep(500);
        server?.Dispose();
        node?.Dispose();
        context?.Dispose();
    }

    public override void ReconnectWithoutAnswers()
    {
        Answers.Reset();
        Reconnect();
    }

    public override async ValueTask DisposeAsync()
    {
        // This waits behind the goal that waits for the answer, so it must come before the answer. More
        // goals can wait in the network, and their client can be gone. The library stops with an error
        // when it answers such a goal.
        Task stopped = StopServerAsync();
        Answers.Set();
        await stopped;
        _node?.Dispose();
        if (_context is not null)
        {
            await _context.DisposeAsync();
        }

        Answers.Dispose();
    }

    public bool CanAccept(Guid id, MovePartActionGoal goal)
    {
        WasAsked = true;
        Answers.Wait();
        return true;
    }

    public void OnAccepted(IActionGoalController<MovePartActionFeedback> controller)
    {
        // The work starts with ExecuteAsync.
    }

    public void OnCompleted(IActionGoalController<MovePartActionFeedback> controller)
    {
        // The arm keeps nothing about the goal.
    }

    public async Task<MovePartActionResult> ExecuteAsync(
        IActionGoalController<MovePartActionFeedback> controller,
        MovePartActionGoal goal,
        CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _goals.Add(goal);
        }

        if (_refusesOrders)
        {
            return new MovePartActionResult("The arm is busy with the order 3.", 0, 0);
        }

        if (Aborts)
        {
            throw new InvalidOperationException("The library aborts the goal after an exception.");
        }

        controller.Report(new MovePartActionFeedback(MovePartActionFeedback.PHASE_PICK, 1));
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                if (_state is OrderState.Done or OrderState.Failed)
                {
                    return new MovePartActionResult(
                        _state is OrderState.Done ? "" : "The arm lost the part B1.",
                        AcceptedAt,
                        EndedAt);
                }

                changed = _changed.Task;
            }

            // The token is not used: the server would say that the goal ended, but a program that
            // stops suddenly says nothing.
            await changed;
        }
    }

    /// <summary>Stops the server on the thread of the library, between two goals.</summary>
    private async Task StopServerAsync()
    {
        if (_context is not null)
        {
            await _context.Yield();
        }

        _server?.Dispose();
    }
}
