namespace Estafet.Scheduler.Plugins;

/// <summary>How one connection to a device ended.</summary>
public abstract record ConnectionEnd
{
    /// <summary>The device sent the last state of the order.</summary>
    /// <param name="Report">The last state.</param>
    public sealed record Ended(OrderReport Report) : ConnectionEnd;

    /// <summary>The connection stopped, and the state of the order is not known.</summary>
    /// <param name="Reason">Why the connection stopped.</param>
    public sealed record Lost(string Reason) : ConnectionEnd;
}

/// <summary>One try to send an order and to follow it until it ends.</summary>
/// <param name="onReport">Gets each state that the device sends. The last one is optional, because the
/// result also has it.</param>
/// <param name="cancellationToken">Ends the try.</param>
public delegate Task<ConnectionEnd> OrderConnection(
    Action<OrderReport> onReport, CancellationToken cancellationToken);

/// <summary>
/// Connects again when the connection to a device stops. The plugin then sends the same order
/// number again, and the device answers with the state of the first order.
/// </summary>
/// <param name="realTime">The time of the computer.</param>
public sealed class ConnectionKeeper(TimeProvider realTime)
{
    /// <summary>After this real time without a connection, the order is failed. The same time is the
    /// limit for the first answer on a new connection. The clock of the run can stand still until this
    /// answer, so it cannot measure the limit.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan _pause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _answerLimit = TimeSpan.FromSeconds(5);

    /// <summary>Follows an order over one or more connections. Repeated states are not reported.
    /// </summary>
    /// <param name="connect">Makes one connection, and follows the order on it.</param>
    /// <param name="onReport">Gets each new state, also the last one.</param>
    /// <param name="cancellationToken">Ends the wait for the order.</param>
    /// <returns>The last state. It is failed after <see cref="Limit"/> without a connection, or without
    /// an answer on a new connection.</returns>
    public async Task<OrderReport> FollowAsync(
        OrderConnection connect, Action<OrderReport> onReport, CancellationToken cancellationToken)
    {
        OrderReport? last = null;
        long? lostAt = null;
        string? lostReason = null;

        void Receive(OrderReport report)
        {
            lostAt = null;
            if (report != last)
            {
                last = report;
                onReport(report);
            }
        }

        OrderReport Fail(string reason)
        {
            var failed = OrderReport.Failed(reason);
            onReport(failed);
            return failed;
        }

        while (true)
        {
            // Before the first answer, the device does not have the order. Its caller has the limit for
            // this.
            ConnectionEnd? end = last is null
                ? await connect(Receive, cancellationToken)
                : await ConnectInTimeAsync(connect, Receive, cancellationToken);
            switch (end)
            {
                case null:
                    return Fail(
                        $"No answer for {Limit.TotalSeconds:0} seconds after a lost connection: "
                        + lostReason);
                case ConnectionEnd.Ended(OrderReport report):
                    Receive(report);
                    return report;
                case ConnectionEnd.Lost(string reason):
                    lostAt ??= realTime.GetTimestamp();
                    lostReason = reason;
                    if (realTime.GetElapsedTime(lostAt.Value) >= Limit)
                    {
                        return Fail($"No connection for {Limit.TotalSeconds:0} seconds: {reason}");
                    }

                    await Task.Delay(_pause, realTime, cancellationToken);
                    break;
                default:
                    throw new InvalidOperationException("The end of the connection is unknown.");
            }
        }
    }

    /// <summary>Asks again and again until the device answers. Each question has a time limit.
    /// </summary>
    /// <param name="answers">Asks the device one time, and tells if it answered.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    public async Task WaitUntilAnswerAsync(
        Func<CancellationToken, Task<bool>> answers, CancellationToken cancellationToken)
    {
        while (!await AnswersInTimeAsync(answers, cancellationToken))
        {
            await Task.Delay(_pause, realTime, cancellationToken);
        }
    }

    /// <summary>Makes one connection to a device that already has the order.</summary>
    /// <returns>The end of the connection, or null when the device gave no answer on it before the
    /// limit.</returns>
    private Task<ConnectionEnd?> ConnectInTimeAsync(
        OrderConnection connect, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
        DoInTimeAsync(
            Limit,
            (removeLimit, end) => connect(
                report =>
                {
                    // The device does the order now, and this can take any time.
                    removeLimit();
                    onReport(report);
                },
                end),
            cancellationToken);

    private Task<bool> AnswersInTimeAsync(
        Func<CancellationToken, Task<bool>> answers, CancellationToken cancellationToken) =>
        DoInTimeAsync(_answerLimit, (_, end) => answers(end), cancellationToken);

    /// <summary>Does the work, and stops it at the limit. The work can remove its limit.</summary>
    /// <returns>The result of the work, or the default value after a stop at the limit.</returns>
    private async Task<T?> DoInTimeAsync<T>(
        TimeSpan time, Func<Action, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = new(time, realTime);
        using var either =
            CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
        try
        {
            return await work(() => limit.CancelAfter(Timeout.InfiniteTimeSpan), either.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return default;
        }
    }
}
