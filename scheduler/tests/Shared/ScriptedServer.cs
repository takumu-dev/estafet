using System.IO.Pipelines;
using System.Net;
using System.Text;

namespace Estafet.Scheduler.Plugins.Tests;

/// <summary>Gives one prepared answer for each request, without a network.</summary>
internal sealed class ScriptedServer : HttpMessageHandler
{
    private readonly Queue<(HttpStatusCode Status, Func<HttpContent> MakeContent)?> _answers = [];

    /// <summary>The method, the path and the body of each request.</summary>
    public List<string> Requests { get; } = [];

    public void Answer(HttpStatusCode status, string body) =>
        _answers.Enqueue((status, () => new StringContent(body, Encoding.UTF8, "application/json")));

    /// <summary>Gives a stream of server-sent events, which ends after the last one.</summary>
    public void AnswerWithEvents(params ReadOnlySpan<string> events)
    {
        StringBuilder stream = new(": connected\n\n");
        foreach (string data in events)
        {
            _ = stream.Append("data: ").Append(data).Append("\n\n");
        }

        _answers.Enqueue((HttpStatusCode.OK, () => new StringContent(stream.ToString())));
    }

    /// <summary>Gives a stream of server-sent events without an end.</summary>
    /// <returns>What the test writes here is in the stream. A flush waits until the client read it.
    /// </returns>
    public PipeWriter AnswerWithOpenEvents()
    {
        Pipe pipe = new(new PipeOptions(pauseWriterThreshold: 2, resumeWriterThreshold: 1));
        _answers.Enqueue((HttpStatusCode.OK, () => new StreamContent(pipe.Reader.AsStream())));
        return pipe.Writer;
    }

    public void Fail() => _answers.Enqueue(null);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null
            ? ""
            : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add($"{request.Method} {request.RequestUri?.AbsolutePath} {body}");
        return _answers.Dequeue() is (HttpStatusCode status, Func<HttpContent> makeContent)
            ? new HttpResponseMessage(status) { Content = makeContent() }
            : throw new HttpRequestException("The connection stopped.");
    }
}
