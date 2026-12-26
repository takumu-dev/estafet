using System.Globalization;

namespace Estafet.Scheduler.Plugins;

/// <summary>Reads the address of a device that uses HTTP or gRPC.</summary>
public static class WebAddress
{
    /// <summary>Reads an address with the form http://host:port or https://host:port.</summary>
    /// <param name="address">The address in the factory file.</param>
    public static Checked<Uri> Read(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out Uri? uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            // A port that is absent is probably an error, but Uri gives it the standard value.
            && uri.Port != 0
            && address.TrimEnd('/').EndsWith(
                string.Create(CultureInfo.InvariantCulture, $":{uri.Port}"),
                StringComparison.Ordinal)
            // The API gives the other parts of the address, so they would have no effect here.
            && uri.PathAndQuery == "/" && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0
            ? new Checked<Uri>.Valid(uri)
            : new Checked<Uri>.NotValid(
                $"The address \"{address}\" does not have the form http://host:port.");
}
