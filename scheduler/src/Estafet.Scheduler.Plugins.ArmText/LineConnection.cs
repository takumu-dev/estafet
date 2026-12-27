using System.Net.Sockets;
using System.Text;

namespace Estafet.Scheduler.Plugins.ArmText;

/// <summary>
/// Sends lines of text over TCP, and gets one line for each of them. It knows the end of a line, the
/// time limit of an answer and the errors that a new connection can repair. It knows no device. Only
/// one question at a time is possible.
/// </summary>
/// <param name="host">The name or the address of the other computer.</param>
/// <param name="port">The port there.</param>
/// <param name="realTime">The time of the computer.</param>
internal sealed class LineConnection(string host, int port, TimeProvider realTime) : IDisposable
{
    private const string _lineEnd = "\r\n";

    /// <summary>The longest line, with its end.</summary>
    private const int _maxLength = 202;
    private static readonly TimeSpan _answerLimit = TimeSpan.FromSeconds(5);
    private TcpClient? _client;

    /// <summary>Closes the connection. The next question opens a new one.</summary>
    public void Close()
    {
        _client?.Dispose();
        _client = null;
    }

    /// <inheritdoc/>
    public void Dispose() => Close();

    /// <summary>
    /// Sends a line, and waits for the answer. It connects first if this is necessary. After a problem
    /// the connection is closed, because a late answer would belong to the wrong question.
    /// </summary>
    /// <param name="line">ASCII text without a line end.</param>
    /// <param name="cancellationToken">Ends the wait. The other program can have the line.</param>
    public async Task<LineAnswer> AskAsync(string line, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = new(_answerLimit, realTime);
        using var either =
            CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
        LineAnswer answer = new LineAnswer.Lost("The question was cancelled.");
        try
        {
            NetworkStream stream = await ConnectAsync(either.Token);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(line + _lineEnd), either.Token);
            answer = await ReadLineAsync(stream, either.Token);
        }
        catch (Exception error) when (error is SocketException or IOException)
        {
            answer = new LineAnswer.Lost(error.Message);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            answer = new LineAnswer.Lost(
                $"There was no answer in {_answerLimit.TotalSeconds:0} seconds.");
        }
        finally
        {
            if (answer is LineAnswer.Lost)
            {
                Close();
            }
        }

        return answer;
    }

    private static async Task<LineAnswer> ReadLineAsync(
        NetworkStream stream, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[_maxLength];
        int length = 0;
        while (length < buffer.Length)
        {
            int count = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
            if (count == 0)
            {
                return new LineAnswer.Lost("The other program closed the connection.");
            }

            length += count;
            string text = Encoding.ASCII.GetString(buffer, 0, length);
            if (text.EndsWith(_lineEnd, StringComparison.Ordinal))
            {
                string line = text[..^_lineEnd.Length];
                return line.Contains(_lineEnd, StringComparison.Ordinal)
                    ? new LineAnswer.Lost("There was more than one answer.")
                    : new LineAnswer.Received(line);
            }
        }

        return new LineAnswer.Lost("The answer is too long.");
    }

    private async Task<NetworkStream> ConnectAsync(CancellationToken cancellationToken)
    {
        if (_client is null)
        {
            // Each line is a full message, so it must not wait for more data.
            _client = new TcpClient { NoDelay = true };
            await _client.ConnectAsync(host, port, cancellationToken);
        }

        return _client.GetStream();
    }
}
