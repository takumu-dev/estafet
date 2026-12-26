namespace Estafet.Scheduler.Plugins;

/// <summary>Reads the address of a device that uses HTTP or gRPC.</summary>
public static class WebAddress
{
    /// <summary>Reads an address with the form http://host:port or https://host:port.</summary>
    /// <param name="address">The address in the factory file.</param>
    public static Checked<Uri> Read(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out Uri? uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            // The API gives the other parts of the address, so they would have no effect here.
            && uri.PathAndQuery == "/" && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0
            ? new Checked<Uri>.Valid(uri)
            : new Checked<Uri>.NotValid(
                $"The address \"{address}\" does not have the form http://host:port.");
}
