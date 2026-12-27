using System.Xml.Linq;

namespace Estafet.Scheduler.Plugins.StorageSoap;

/// <summary>What came back after a request to a SOAP service.</summary>
internal abstract record SoapAnswer
{
    /// <summary>The service gave a message.</summary>
    /// <param name="Message">The element in the body of the envelope.</param>
    public sealed record Received(XElement Message) : SoapAnswer;

    /// <summary>The service answered with a SOAP fault.</summary>
    /// <param name="Text">The faultstring, which is a sentence for people.</param>
    /// <param name="Detail">The element in the detail, if there is one.</param>
    public sealed record Fault(string Text, XElement? Detail) : SoapAnswer;

    /// <summary>There is no answer, or it is not a SOAP message.</summary>
    /// <param name="Reason">What went wrong.</param>
    public sealed record Lost(string Reason) : SoapAnswer;
}
