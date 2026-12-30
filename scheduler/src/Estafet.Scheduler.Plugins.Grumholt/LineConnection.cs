using System.Text;
using Estafet.Scheduler.TcpConnections;

namespace Estafet.Scheduler.Plugins.Grumholt;

/// <summary>
/// Sends lines of text over TCP, and gets one line for each of them. It knows the form of a line, and
/// it knows no device. Only one question at a time is possible.
/// </summary>
/// <param name="tcp">The connection to the other program. The disposal also disposes it.</param>
internal sealed class LineConnection(TcpConnection tcp) : IDisposable
{
    private const string _lineEnd = "\r\n";

    /// <summary>The longest line, with its end.</summary>
    private const int _maxLength = 202;

    /// <summary>Closes the connection. The next question opens a new one.</summary>
    public void Close() => tcp.Close();

    /// <inheritdoc/>
    public void Dispose() => tcp.Dispose();

    /// <summary>Sends a line, and waits for the answer.</summary>
    /// <param name="line">ASCII text without a line end.</param>
    /// <param name="cancellationToken">Ends the wait. The other program can have the line.</param>
    /// <returns>The answer without its line end.</returns>
    public Task<TcpAnswer<string>> AskAsync(string line, CancellationToken cancellationToken) =>
        tcp.AskAsync(
            async (stream, cancellation) =>
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes(line + _lineEnd), cancellation);
                return await ReadLineAsync(stream, cancellation);
            },
            cancellationToken);

    private static async Task<TcpAnswer<string>> ReadLineAsync(
        Stream stream, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[_maxLength];
        int length = 0;
        while (length < buffer.Length)
        {
            length += await stream.ReadAtLeastAsync(
                buffer.AsMemory(length), 1, cancellationToken: cancellationToken);
            string text = Encoding.ASCII.GetString(buffer, 0, length);
            if (text.EndsWith(_lineEnd, StringComparison.Ordinal))
            {
                string line = text[..^_lineEnd.Length];
                return line.Contains(_lineEnd, StringComparison.Ordinal)
                    ? new TcpAnswer<string>.Lost("There was more than one answer.")
                    : new TcpAnswer<string>.Received(line);
            }
        }

        return new TcpAnswer<string>.Lost("The answer is too long.");
    }
}
