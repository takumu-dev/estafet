using System.Buffers.Binary;
using Estafet.Scheduler.Plugins.Tests;

namespace Estafet.Scheduler.Plugins.WashModbus.Tests;

/// <summary>Answers Modbus TCP messages. All messages are bytes in the hexadecimal form.</summary>
/// <param name="answer">Gets a request, and returns exactly the bytes to send. Null closes the
/// connection.</param>
internal sealed class ModbusServer(Func<string, string?> answer) : TcpTestServer<string>
{
    protected override async Task<string?> ReadAsync(
        Stream stream, CancellationToken cancellationToken)
    {
        byte[] start = new byte[6];
        await stream.ReadExactlyAsync(start, cancellationToken);
        byte[] end = new byte[BinaryPrimitives.ReadUInt16BigEndian(start.AsSpan(4))];
        await stream.ReadExactlyAsync(end, cancellationToken);
        return string.Join(' ', start.Concat(end).Select(value => value.ToString("X2", null)));
    }

    protected override byte[]? Answer(string request) =>
        answer(request) is string text
            ? Convert.FromHexString(text.Replace(" ", "", StringComparison.Ordinal))
            : null;
}
