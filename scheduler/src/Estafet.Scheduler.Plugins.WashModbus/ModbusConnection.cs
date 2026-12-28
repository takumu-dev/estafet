using System.Buffers.Binary;
using Estafet.Scheduler.TcpConnections;

namespace Estafet.Scheduler.Plugins.WashModbus;

/// <summary>
/// Reads and writes the registers of a device with Modbus TCP. It knows the form of the messages, and
/// it does not know what the registers mean. Only one request at a time is possible.
/// </summary>
/// <param name="tcp">The connection to the device. The disposal also disposes it.</param>
internal sealed class ModbusConnection(TcpConnection tcp) : IDisposable
{
    /// <summary>The number of the message, the protocol, the number of the bytes that follow, and the
    /// unit.</summary>
    private const int _headerSize = 7;

    /// <summary>The unit is one of the bytes that follow the length in the header.</summary>
    private const int _unitSize = 1;

    /// <summary>The device is directly at the address, and not behind a gateway.</summary>
    private const byte _unit = 0xFF;

    private const byte _readInputRegisters = 4;
    private const byte _writeRegisters = 16;

    /// <summary>The device sets this bit of the function when it gives an exception code.</summary>
    private const byte _exception = 0x80;

    /// <summary>The longest message after the header, with the unit.</summary>
    private const int _maxLength = 254;

    private ushort _message;

    /// <summary>Closes the connection. The next request opens a new one.</summary>
    public void Close() => tcp.Close();

    /// <inheritdoc/>
    public void Dispose() => tcp.Dispose();

    /// <summary>Reads input registers.</summary>
    /// <param name="address">The first register.</param>
    /// <param name="count">How many registers, not more than 125.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    public Task<ModbusAnswer> ReadInputAsync(
        ushort address, byte count, CancellationToken cancellationToken)
    {
        byte size = checked((byte)(2 * count));
        return AskAsync(
            [_readInputRegisters, .. Bytes(address), .. Bytes(count)],
            answer => answer.Length == 2 + size && answer[1] == size ? ReadNumbers(answer[2..]) : null,
            cancellationToken);
    }

    /// <summary>Writes holding registers in one request.</summary>
    /// <param name="address">The first register.</param>
    /// <param name="values">The new values, not more than 123.</param>
    /// <param name="cancellationToken">Ends the wait. The device can have the request.</param>
    public Task<ModbusAnswer> WriteAsync(
        ushort address, IReadOnlyList<ushort> values, CancellationToken cancellationToken)
    {
        // The device repeats this part of the request.
        byte[] start = [_writeRegisters, .. Bytes(address), .. Bytes((ushort)values.Count)];
        return AskAsync(
            [.. start, checked((byte)(2 * values.Count)), .. values.SelectMany(Bytes)],
            answer => answer.AsSpan().SequenceEqual(start) ? [] : null,
            cancellationToken);
    }

    /// <summary>Sends a request that starts with its function.</summary>
    /// <param name="request">The bytes after the header.</param>
    /// <param name="read">Gets the registers of an answer, or null if the answer is not valid.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    private async Task<ModbusAnswer> AskAsync(
        byte[] request, Func<byte[], ushort[]?> read, CancellationToken cancellationToken)
    {
        byte function = request[0];
        TcpAnswer<ModbusAnswer> result = await tcp.AskAsync<ModbusAnswer>(
            async (stream, cancellation) =>
                await SendAsync(stream, request, cancellation) switch
                {
                    [byte refused, byte code] when refused == (function | _exception) =>
                        new TcpAnswer<ModbusAnswer>.Received(new ModbusAnswer.Refused(code)),
                    byte[] answer when answer[0] == function
                        && read(answer) is ushort[] registers =>
                        new TcpAnswer<ModbusAnswer>.Received(new ModbusAnswer.Received(registers)),
                    _ => new TcpAnswer<ModbusAnswer>.Lost("The answer of the device is not valid."),
                },
            cancellationToken);
        return result switch
        {
            TcpAnswer<ModbusAnswer>.Received(ModbusAnswer answer) => answer,
            TcpAnswer<ModbusAnswer>.Lost(string reason) => new ModbusAnswer.Lost(reason),
            _ => throw new InvalidOperationException("The answer is unknown."),
        };
    }

    /// <summary>Returns the answer without its header, or null if the header is not valid.</summary>
    private async Task<byte[]?> SendAsync(
        Stream stream, byte[] request, CancellationToken cancellationToken)
    {
        _message++;
        await stream.WriteAsync(
            (byte[])
            [
                .. Bytes(_message), 0, 0, .. Bytes((ushort)(_unitSize + request.Length)), _unit,
                .. request,
            ],
            cancellationToken);

        byte[] header = new byte[_headerSize];
        await stream.ReadExactlyAsync(header, cancellationToken);
        ushort[] numbers = ReadNumbers(header[..^_unitSize]);
        // The shortest answer has a function and one more byte.
        if (numbers is not [ushort message, 0, >= _unitSize + 2 and <= _maxLength and ushort length]
            || message != _message)
        {
            return null;
        }

        byte[] answer = new byte[length - _unitSize];
        await stream.ReadExactlyAsync(answer, cancellationToken);
        return answer;
    }

    private static byte[] Bytes(ushort value)
    {
        byte[] bytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        return bytes;
    }

    private static ushort[] ReadNumbers(byte[] bytes) =>
        [.. bytes.Chunk(2).Select(pair => BinaryPrimitives.ReadUInt16BigEndian(pair))];
}
