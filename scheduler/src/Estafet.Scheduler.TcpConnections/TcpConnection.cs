using System.Net.Sockets;

namespace Estafet.Scheduler.TcpConnections;

/// <summary>
/// Speaks to a device with an API directly over TCP, which has one answer for each question. It knows
/// the rules that are the same for all these APIs: when to connect, the time limit of an answer, and
/// the errors that a new connection can repair. It does not know the form of the messages. Only one
/// question at a time is possible.
/// </summary>
/// <param name="host">The name or the address of the other computer.</param>
/// <param name="port">The port there.</param>
/// <param name="realTime">The time of the computer.</param>
public sealed class TcpConnection(string host, int port, TimeProvider realTime) : IDisposable
{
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
    /// Asks a question. It connects first if this is necessary. After a problem the connection is
    /// closed, because a late answer would belong to the wrong question.
    /// </summary>
    /// <typeparam name="T">The form of the answer.</typeparam>
    /// <param name="ask">Writes the question to the stream, and reads the answer from it.</param>
    /// <param name="cancellationToken">Ends the wait. The other program can have the question.</param>
    public async Task<TcpAnswer<T>> AskAsync<T>(
        Func<Stream, CancellationToken, Task<TcpAnswer<T>>> ask, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ask);
        using CancellationTokenSource limit = new(_answerLimit, realTime);
        using var either =
            CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
        TcpAnswer<T> answer = new TcpAnswer<T>.Lost("The question was cancelled.");
        try
        {
            answer = await ask(await ConnectAsync(either.Token), either.Token);
        }
        catch (EndOfStreamException)
        {
            answer = new TcpAnswer<T>.Lost("The other program closed the connection.");
        }
        catch (Exception error) when (error is SocketException or IOException)
        {
            answer = new TcpAnswer<T>.Lost(error.Message);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            answer = new TcpAnswer<T>.Lost(
                $"There was no answer in {_answerLimit.TotalSeconds:0} seconds.");
        }
        finally
        {
            if (answer is TcpAnswer<T>.Lost)
            {
                Close();
            }
        }

        return answer;
    }

    private async Task<NetworkStream> ConnectAsync(CancellationToken cancellationToken)
    {
        if (_client is null)
        {
            // Each question is a full message, so it must not wait for more data.
            _client = new TcpClient { NoDelay = true };
            await _client.ConnectAsync(host, port, cancellationToken);
        }

        return _client.GetStream();
    }
}
