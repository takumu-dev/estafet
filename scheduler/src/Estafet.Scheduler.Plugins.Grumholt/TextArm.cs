using System.Globalization;
using System.Text.RegularExpressions;
using Estafet.Scheduler.TcpConnections;

namespace Estafet.Scheduler.Plugins.Grumholt;

/// <summary>An arm with the text commands in api/arm-text/README.md.</summary>
internal sealed partial class TextArm(
    string name,
    LineConnection lines,
    ConnectionKeeper connections,
    IRunClock clock,
    TimeSpan askInterval) : IArm
{
    private const string _stopping = "9";

    public string Name => name;

    public ValueTask DisposeAsync()
    {
        lines.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>The arm is ready when it answers, also when it does not know this order.</summary>
    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) =>
        connections.WaitUntilAnswerAsync(
            async cancellation =>
                await lines.AskAsync(StateCommand(1), cancellation) is TcpAnswer<string>.Received,
            cancellationToken);

    public async Task<OrderReport> MoveAsync(
        MoveOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken)
    {
        bool isRunning = false;
        // The clock stands still until the answer to each question, also after a lost connection.
        using IClockHold hold = clock.Hold();
        return await connections.FollowAsync(
            (receive, cancellation) => ConnectAsync(
                order,
                hold,
                report =>
                {
                    // After a new connection, the arm accepts the same order again.
                    isRunning |= report.State is OrderState.Running;
                    receive(isRunning ? new OrderReport(OrderState.Running) : report);
                },
                cancellation),
            onReport,
            cancellationToken);
    }

    private async Task<ConnectionEnd> ConnectAsync(
        MoveOrder order,
        IClockHold hold,
        Action<OrderReport> receive,
        CancellationToken cancellationToken)
    {
        string command = MoveCommand(order);
        while (true)
        {
            ConnectionEnd? end = await AskAsync(command, receive, cancellationToken);
            if (end is not null)
            {
                return end;
            }

            await hold.WaitUntilAsync(clock.Now + askInterval, cancellationToken);
            command = StateCommand(order.Number);
        }
    }

    /// <summary>Sends one command. Returns null when the order continues.</summary>
    private async Task<ConnectionEnd?> AskAsync(
        string command, Action<OrderReport> receive, CancellationToken cancellationToken)
    {
        switch (await lines.AskAsync(command, cancellationToken))
        {
            case TcpAnswer<string>.Received(string text):
                ConnectionEnd? end = Translate(text, receive);
                if (end is ConnectionEnd.Lost)
                {
                    lines.Close();
                }

                return end;
            case TcpAnswer<string>.Lost(string reason):
                return new ConnectionEnd.Lost(reason);
            default:
                throw new InvalidOperationException("The answer is unknown.");
        }
    }

    private static ConnectionEnd? Translate(string answer, Action<OrderReport> receive)
    {
        switch (answer)
        {
            case "OK":
                receive(new OrderReport(OrderState.Accepted));
                return null;
            case "RUNNING":
                receive(new OrderReport(OrderState.Running));
                return null;
            case "DONE":
                return new ConnectionEnd.Ended(new OrderReport(OrderState.Done));
            default:
                Match problem = ProblemForm().Match(answer);
                string text = problem.Groups["text"].Value;
                return (problem.Groups["word"].Value, problem.Groups["code"].Value) switch
                {
                    // An arm that starts again can do the same order later.
                    ("ERROR", _stopping) => new ConnectionEnd.Lost("The program of the arm stops."),
                    ("ERROR", _) => new ConnectionEnd.Ended(
                        OrderReport.Failed($"The arm refused the order: {text}.")),
                    ("FAILED", _) => new ConnectionEnd.Ended(
                        OrderReport.Failed($"The arm did not complete the order: {text}.")),
                    _ => new ConnectionEnd.Lost("The answer of the arm is not valid."),
                };
        }
    }

    /// <summary>The API has capital letters, and the names in the factory file have small ones.
    /// </summary>
    private static string MoveCommand(MoveOrder order) => string.Create(
        CultureInfo.InvariantCulture,
        $"MOVE {order.Number} {order.Part} {order.From} {order.To}").ToUpperInvariant();

    private static string StateCommand(int order) =>
        string.Create(CultureInfo.InvariantCulture, $"STATE {order}");

    [GeneratedRegex("^(?<word>ERROR|FAILED) (?<code>[0-9]+) (?<text>[A-Z][A-Z ]*)$")]
    private static partial Regex ProblemForm();
}
