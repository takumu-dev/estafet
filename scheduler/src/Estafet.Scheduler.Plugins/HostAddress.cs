using System.Globalization;

namespace Estafet.Scheduler.Plugins;

/// <summary>Reads the address of a program: a scheme, a host and a port.</summary>
public static class HostAddress
{
    /// <summary>Reads an address with the form scheme://host:port.</summary>
    /// <param name="address">The address in the factory file.</param>
    /// <param name="schemes">The permitted schemes. The message about an error shows the first one.
    /// </param>
    public static Checked<Uri> Read(string address, params ReadOnlySpan<string> schemes) =>
        Uri.TryCreate(address, UriKind.Absolute, out Uri? uri)
            && schemes.Contains(uri.Scheme)
            && uri.Host.Length > 0
            // A port that is absent is probably an error, but Uri can give it a standard value.
            && uri.Port > 0
            && address.TrimEnd('/').EndsWith(
                string.Create(CultureInfo.InvariantCulture, $":{uri.Port}"),
                StringComparison.Ordinal)
            // The API gives the other parts of the address, so they would have no effect here.
            && uri.PathAndQuery is "" or "/" && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0
            ? new Checked<Uri>.Valid(uri)
            : new Checked<Uri>.NotValid(
                $"The address \"{address}\" does not have the form {schemes[0]}://host:port.");
}
