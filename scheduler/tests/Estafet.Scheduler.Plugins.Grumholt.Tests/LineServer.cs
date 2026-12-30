using System.Text;
using Estafet.Scheduler.Plugins.Testing;

namespace Estafet.Scheduler.Plugins.Grumholt.Tests;

/// <summary>Answers lines of text. A request is a line without its end.</summary>
/// <param name="answer">Gets a line without its end, and returns exactly the text to send. Null closes
/// the connection.</param>
internal sealed class LineServer(Func<string, string?> answer) : TcpTestServer<string>
{
    protected override async Task<string?> ReadAsync(
        Stream stream, CancellationToken cancellationToken)
    {
        StringBuilder line = new();
        byte[] next = new byte[1];
        while (await stream.ReadAsync(next, cancellationToken) == 1)
        {
            _ = line.Append((char)next[0]);
            if (line.ToString().EndsWith("\r\n", StringComparison.Ordinal))
            {
                return line.ToString()[..^2];
            }
        }

        return null;
    }

    protected override byte[]? Answer(string request) =>
        answer(request) is string text ? Encoding.Latin1.GetBytes(text) : null;
}
