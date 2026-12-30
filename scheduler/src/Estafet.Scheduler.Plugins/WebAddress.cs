namespace Estafet.Scheduler.Plugins;

/// <summary>Reads the address of a program that uses HTTP or gRPC.</summary>
public static class WebAddress
{
    /// <summary>Reads an address with the form http://host:port or https://host:port.</summary>
    /// <param name="address">The address in the factory file.</param>
    public static Checked<Uri> Read(string address) =>
        HostAddress.Read(address, Uri.UriSchemeHttp, Uri.UriSchemeHttps);
}
