using System.Net.Http.Headers;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Estafet.Scheduler.Plugins.StorageSoap;

/// <summary>
/// Speaks to a service with SOAP 1.1. It knows the envelope, the faults, the time limit of a request
/// and the errors that a new connection can repair. It knows no device.
/// </summary>
/// <param name="http">The client with the address of the service. The disposal also disposes it.
/// </param>
internal sealed class SoapConnection(HttpClient http) : IDisposable
{
    private static readonly XNamespace _soap = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly TimeSpan _requestLimit = TimeSpan.FromSeconds(5);

    // The reader refuses a document type, so a message cannot read files or use much memory.
    private static readonly XmlReaderSettings _reading =
        new() { Async = true, DtdProcessing = DtdProcessing.Prohibit };

    /// <summary>Makes a connection object. It connects with the first request.</summary>
    /// <param name="service">The full address of the service.</param>
    public static SoapConnection Open(Uri service) =>
#pragma warning disable CA2000 // The connection disposes the client.
        new(new HttpClient { BaseAddress = service, Timeout = _requestLimit });
#pragma warning restore CA2000

    /// <inheritdoc/>
    public void Dispose() => http.Dispose();

    /// <summary>Sends a message, and waits for the answer.</summary>
    /// <param name="action">The SOAPAction of the operation.</param>
    /// <param name="message">The element for the body of the envelope.</param>
    /// <param name="cancellationToken">Ends the wait. The service can have the message.</param>
    public async Task<SoapAnswer> CallAsync(
        string action, XElement message, CancellationToken cancellationToken)
    {
        XElement envelope = new(
            _soap + "Envelope",
            new XAttribute(XNamespace.Xmlns + "soap", _soap),
            new XElement(_soap + "Body", message));
        using StringContent content = new(
            envelope.ToString(SaveOptions.DisableFormatting),
            Encoding.UTF8,
            new MediaTypeHeaderValue("text/xml", "utf-8"));
        // The standard has the quotation marks.
        content.Headers.Add("SOAPAction", $"\"{action}\"");
        try
        {
            using HttpResponseMessage response =
                await http.PostAsync((Uri?)null, content, cancellationToken);
            await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = XmlReader.Create(body, _reading);
            return ReadEnvelope(
                await XElement.LoadAsync(reader, LoadOptions.None, cancellationToken));
        }
        catch (Exception error) when (IsProblem(error, cancellationToken))
        {
            return new SoapAnswer.Lost(error.Message);
        }
    }

    private static SoapAnswer ReadEnvelope(XElement envelope)
    {
        XElement? content = envelope.Name == _soap + "Envelope"
            ? envelope.Element(_soap + "Body")?.Elements().FirstOrDefault()
            : null;
        if (content is null)
        {
            return new SoapAnswer.Lost("The answer is not a SOAP message.");
        }

        // The elements in a fault have no namespace.
        return content.Name == _soap + "Fault"
            ? new SoapAnswer.Fault(
                content.Element("faultstring")?.Value ?? "The service gave no reason.",
                content.Element("detail")?.Elements().FirstOrDefault())
            : new SoapAnswer.Received(content);
    }

    /// <summary>
    /// Tells if the connection is the problem, and not a stop of the scheduler. The time limit of the
    /// HTTP client also ends a request as cancelled.
    /// </summary>
    private static bool IsProblem(Exception error, CancellationToken cancellationToken) =>
        error is HttpRequestException or IOException or XmlException
        || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested);
}
