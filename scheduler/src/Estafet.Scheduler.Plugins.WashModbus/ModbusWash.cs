using System.Globalization;

namespace Estafet.Scheduler.Plugins.WashModbus;

/// <summary>A wash machine with the registers in api/wash-modbus/README.md.</summary>
internal sealed class ModbusWash(
    string name,
    ModbusConnection modbus,
    ConnectionKeeper connections,
    IRunClock clock,
    TimeSpan askInterval) : IMachine
{
    /// <summary>The first holding register.</summary>
    private const ushort _orderAddress = 0;

    private const ushort _start = 1;

    /// <summary>The exception code of a device that can do the same request later.</summary>
    private const byte _deviceBusy = 6;

    public string Name => name;

    public ValueTask DisposeAsync()
    {
        modbus.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>The wash is ready when it shows its registers.</summary>
    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) =>
        connections.WaitUntilAnswerAsync(
            async cancellation => await ReadStatusAsync(cancellation) is ModbusAnswer.Received,
            cancellationToken);

    public async Task<OrderReport> ProcessAsync(
        ProcessOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken)
    {
        RemainingTime remaining = new();
        // The clock stands still until the answer to each question, also after a lost connection.
        using IClockHold hold = clock.Hold();
        return await connections.FollowAsync(
            (receive, cancellation) => ConnectAsync(order, hold, remaining, receive, cancellation),
            onReport,
            cancellationToken);
    }

    private async Task<ConnectionEnd> ConnectAsync(
        ProcessOrder order,
        IClockHold hold,
        RemainingTime remaining,
        Action<OrderReport> receive,
        CancellationToken cancellationToken)
    {
        if (order.Program is < 0 or > ushort.MaxValue)
        {
            return Refused("the number of the program does not fit into its register");
        }

        // The wash does not start an order again that it knows.
        ModbusAnswer answer = await modbus.WriteAsync(
            _orderAddress,
            [(ushort)(order.Number >> 16), (ushort)order.Number, (ushort)order.Program, _start],
            cancellationToken);
        if (EndWithoutAnswer(answer) is ConnectionEnd notStarted)
        {
            return notStarted;
        }

        while (true)
        {
            answer = await ReadStatusAsync(cancellationToken);
            ConnectionEnd? end = answer is ModbusAnswer.Received(IReadOnlyList<ushort> registers)
                ? Translate(WashStatus.From(registers), order.Number, remaining, receive)
                : EndWithoutAnswer(answer);
            if (end is ConnectionEnd.Lost)
            {
                modbus.Close();
            }

            if (end is not null)
            {
                return end;
            }

            await hold.WaitUntilAsync(clock.Now + askInterval, cancellationToken);
        }
    }

    private Task<ModbusAnswer> ReadStatusAsync(CancellationToken cancellationToken) =>
        modbus.ReadInputAsync(WashStatus.Address, WashStatus.Count, cancellationToken);

    /// <summary>Returns null when the wash did the request.</summary>
    private static ConnectionEnd? EndWithoutAnswer(ModbusAnswer answer) => answer switch
    {
        ModbusAnswer.Received => null,
        ModbusAnswer.Refused(_deviceBusy) =>
            new ConnectionEnd.Lost("The wash cannot decide about the order now."),
        ModbusAnswer.Refused(byte code) => new ConnectionEnd.Ended(OrderReport.Failed(
            string.Create(
                CultureInfo.InvariantCulture,
                $"The wash refused the request with the Modbus exception code {code}."))),
        ModbusAnswer.Lost(string reason) => new ConnectionEnd.Lost(reason),
        _ => throw new InvalidOperationException("The answer is unknown."),
    };

    /// <summary>Returns null when the order continues.</summary>
    private ConnectionEnd? Translate(
        WashStatus status, int order, RemainingTime remaining, Action<OrderReport> receive)
    {
        if (status.Order != order)
        {
            return status.Refusal switch
            {
                // A wash that started again does not know its earlier orders.
                WashRefusal.None => new ConnectionEnd.Lost("The wash does not know the order."),
                WashRefusal.Busy => Refused("it does a different order"),
                WashRefusal.NoPart => Refused("there is no part in it"),
                WashRefusal.UnknownProgram => Refused("it does not have this program"),
                _ => Refused($"it gave the unknown reason {status.Refusal:D}"),
            };
        }

        switch (status.State)
        {
            case WashState.Running:
                receive(new OrderReport(
                    OrderState.Running,
                    ExpectedEnd: remaining.ExpectedEnd(clock.Now, status.RemainingSeconds)));
                return null;
            case WashState.Done:
                return new ConnectionEnd.Ended(new OrderReport(OrderState.Done));
            case WashState.Failed:
                return new ConnectionEnd.Ended(OrderReport.Failed(
                    "The wash did not complete the order, because its program stopped."));
            case WashState.Ready:
            default:
                return new ConnectionEnd.Lost("The state of the wash is not valid.");
        }
    }

    private static ConnectionEnd.Ended Refused(string reason) =>
        new(OrderReport.Failed($"The wash refused the order: {reason}."));
}
