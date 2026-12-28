namespace Estafet.Scheduler.Execution;

/// <summary>
/// Makes each device get its orders in the sequence of the plan. Without this, two orders of the same
/// time could change their sequence in the network. A fleet manager could then select different vehicles
/// for them in the next run.
/// </summary>
internal sealed class OrderSequence
{
    /// <summary>The last turn at each device.</summary>
    private readonly Dictionary<string, Turn> _last = [];

    /// <summary>Returns the turn of the next order for a device.</summary>
    public Turn Next(string device)
    {
        Turn turn = new(_last.GetValueOrDefault(device));
        _last[device] = turn;
        return turn;
    }

    /// <summary>The turn of one order. It ends when the device answers to the order.</summary>
    internal sealed class Turn(Turn? before)
    {
        private readonly TaskCompletionSource _end =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Waits until the turn before this one ends.</summary>
        public Task WaitAsync() => before?._end.Task ?? Task.CompletedTask;

        /// <summary>Ends the turn. A second call changes nothing.</summary>
        public void End() => _end.TrySetResult();
    }
}
