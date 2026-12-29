using System.Text;
using Estafet.Scheduler.RestConnections;
using Estafet.Scheduler.TcpConnections;

namespace Estafet.Scheduler.Plugins.Tests.TwoApis;

/// <summary>What the two APIs of the vendor have in common.</summary>
internal interface IMachineApi : IDisposable
{
    Task<bool> AnswersAsync(CancellationToken cancellationToken);

    /// <summary>Sends an order, or asks for its state.</summary>
    /// <returns>The end of the connection, or null when the order continues.</returns>
    Task<ConnectionEnd?> AskAsync(
        int order, bool isNew, Action<OrderReport> receive, CancellationToken cancellationToken);
}

/// <summary>A machine that sends no events, so the plugin asks for the state each second.</summary>
internal sealed class Machine(
    string name, IMachineApi api, ConnectionKeeper connections, IRunClock clock) : IMachine
{
    private static readonly TimeSpan _askInterval = TimeSpan.FromSeconds(1);

    public string Name => name;

    public ValueTask DisposeAsync()
    {
        api.Dispose();
        return ValueTask.CompletedTask;
    }

    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) =>
        connections.WaitUntilAnswerAsync(api.AnswersAsync, cancellationToken);

    public async Task<OrderReport> ProcessAsync(
        ProcessOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken)
    {
        using IClockHold hold = clock.Hold();
        return await connections.FollowAsync(
            async (receive, cancellation) =>
            {
                bool isNew = true;
                while (true)
                {
                    if (await api.AskAsync(order.Number, isNew, receive, cancellation)
                        is ConnectionEnd end)
                    {
                        return end;
                    }

                    isNew = false;
                    await hold.WaitUntilAsync(clock.Now + _askInterval, cancellation);
                }
            },
            onReport,
            cancellationToken);
    }
}

/// <summary>"START 7" and "STATE 7" have one byte as the answer: the first letter of the
/// state.</summary>
internal sealed class TextApi(TcpConnection tcp) : IMachineApi
{
    public void Dispose() => tcp.Dispose();

    public async Task<bool> AnswersAsync(CancellationToken cancellationToken) =>
        await SendAsync("STATE 1", cancellationToken) is TcpAnswer<char>.Received;

    public async Task<ConnectionEnd?> AskAsync(
        int order, bool isNew, Action<OrderReport> receive, CancellationToken cancellationToken)
    {
        switch (await SendAsync($"{(isNew ? "START" : "STATE")} {order}", cancellationToken))
        {
            case TcpAnswer<char>.Received('D'):
                return new ConnectionEnd.Ended(new OrderReport(OrderState.Done));
            case TcpAnswer<char>.Received('F'):
                return new ConnectionEnd.Ended(OrderReport.Failed("The machine has an error."));
            case TcpAnswer<char>.Received:
                receive(new OrderReport(OrderState.Running));
                return null;
            case TcpAnswer<char>.Lost(string reason):
                return new ConnectionEnd.Lost(reason);
            default:
                throw new InvalidOperationException("The answer is unknown.");
        }
    }

    private Task<TcpAnswer<char>> SendAsync(string command, CancellationToken cancellationToken) =>
        tcp.AskAsync<char>(
            async (stream, cancellation) =>
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes(command + "\n"), cancellation);
                byte[] answer = new byte[1];
                await stream.ReadExactlyAsync(answer, cancellation);
                return new TcpAnswer<char>.Received((char)answer[0]);
            },
            cancellationToken);
}

/// <summary>POST and GET of "orders/7" have a JSON object with the state as the answer.</summary>
internal sealed class RestApi(RestConnection rest) : IMachineApi
{
    public void Dispose() => rest.Dispose();

    public Task<bool> AnswersAsync(CancellationToken cancellationToken) =>
        rest.AnswersAsync("orders/1", cancellationToken);

    public async Task<ConnectionEnd?> AskAsync(
        int order, bool isNew, Action<OrderReport> receive, CancellationToken cancellationToken)
    {
        RestAnswer<OrderReport> answer = isNew
            ? await rest.PostAsync<OrderReport>($"orders/{order}", body: null, cancellationToken)
            : await rest.GetAsync<OrderReport>($"orders/{order}", cancellationToken);
        switch (answer)
        {
            case RestAnswer<OrderReport>.Received(OrderReport report, _) when report.IsFinal:
                return new ConnectionEnd.Ended(report);
            case RestAnswer<OrderReport>.Received(OrderReport report, _):
                receive(report);
                return null;
            case RestAnswer<OrderReport>.NotReceived(ConnectionEnd end):
                return end;
            default:
                throw new InvalidOperationException("The answer is unknown.");
        }
    }
}
